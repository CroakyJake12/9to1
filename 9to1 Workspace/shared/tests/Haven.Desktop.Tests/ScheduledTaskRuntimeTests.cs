using Haven.Application;
using Haven.Application.Automations;
using Haven.Core;
using Haven.Infrastructure;

namespace Haven.Desktop.Tests;

public sealed class ScheduledTaskRuntimeTests
{
    [Fact]
    public async Task ConditionRunPersistsOneSuccessfulRun()
    {
        var repository = new MemoryAutomationRepository();
        var model = new FakeModelClient("{\"conditionMet\":true,\"report\":\"The release is available.\"}");
        var runner = new ScheduledTaskRunner(repository, model, new ScheduledTaskScheduleCalculator());
        var task = Definition(AutomationScheduleKind.ConditionWatch, enabled: true);
        await repository.UpsertAsync(task, CancellationToken.None);

        var run = await runner.RunOneAsync(task, DateTimeOffset.UtcNow, CancellationToken.None);

        Assert.Equal(AutomationRunStatus.Succeeded, run.Status);
        Assert.Single(repository.Runs);
        Assert.Contains("conditionMet", run.Result ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("release", run.Result ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task FailedRunRetriesThreeTimesAndPersistsFailure()
    {
        var repository = new MemoryAutomationRepository();
        var model = new FakeModelClient("unused") { Failure = new IOException("Provider unavailable.") };
        var runner = new ScheduledTaskRunner(repository, model, new ScheduledTaskScheduleCalculator());
        var task = Definition(AutomationScheduleKind.Daily, enabled: false);
        await repository.UpsertAsync(task, CancellationToken.None);

        var run = await runner.RunOneAsync(task, DateTimeOffset.UtcNow, CancellationToken.None);

        Assert.Equal(3, model.CompleteCount);
        Assert.Equal(AutomationRunStatus.Failed, run.Status);
        Assert.Contains("Provider unavailable", run.Error ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.Single(repository.Runs);
        Assert.Null(repository.Definitions[task.Id].NextRunAt);
    }

    [Fact]
    public void UnstructuredConditionResponseFailsClosed()
    {
        var result = ScheduledTaskConditionParser.Parse("maybe, but I cannot tell");
        Assert.False(result.ConditionMet);
        Assert.Contains("unstructured", result.Report, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Due_runner_never_executes_through_a_store_without_atomic_admission()
    {
        var ct = TestContext.Current.CancellationToken;
        var repository = new MemoryAutomationRepository();
        var model = new FakeModelClient("must not run");
        var now = DateTimeOffset.UtcNow;
        var task = Definition(AutomationScheduleKind.Daily, enabled: true) with { NextRunAt = now.AddMinutes(-1) };
        await repository.UpsertAsync(task, ct);

        var result = await new ScheduledTaskRunner(repository, model, new ScheduledTaskScheduleCalculator()).RunDueAsync(now, ct);

        Assert.Equal(new ScheduledTaskBatchResult(1, 0, 0, 0, 1), result);
        Assert.Equal(0, model.CompleteCount);
        Assert.Empty(repository.Runs);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Due_runner_does_not_dispatch_if_exact_SQLite_occurrence_was_disabled_or_edited(bool disable)
    {
        var ct = TestContext.Current.CancellationToken;
        using var paths = new ScheduledPaths();
        var database = new SqliteDatabase(paths);
        await database.InitializeAsync(ct);
        var writer = new AutomationRepository(database);
        var now = DateTimeOffset.UtcNow;
        var original = Definition(AutomationScheduleKind.Daily, enabled: true) with { NextRunAt = now.AddMinutes(-1) };
        await writer.UpsertAsync(original, ct);
        var changed = disable ? original with { IsEnabled = false }
            : original with { Instruction = "New saved instruction (same UpdatedAt on purpose)." };
        var intercepted = new DueReadBarrier(new AutomationRepository(database), () => writer.UpsertAsync(changed, ct));
        var model = new FakeModelClient("must not run");
        var runner = new ScheduledTaskRunner(intercepted, model, new ScheduledTaskScheduleCalculator());

        var result = await runner.RunDueAsync(now, ct);

        Assert.Equal(new ScheduledTaskBatchResult(1, 0, 0, 0, 1), result);
        Assert.Equal(0, model.CompleteCount);
        Assert.Empty(await writer.GetRunsAsync(original.Id, 5, ct));
        Assert.Equal(changed, Assert.Single(await writer.GetAllAsync(ct)));
    }

    [Fact]
    public async Task Actual_SQLite_due_completion_retains_a_newer_schedule_without_losing_the_older_result()
    {
        var ct = TestContext.Current.CancellationToken;
        using var paths = new ScheduledPaths();
        var database = new SqliteDatabase(paths);
        await database.InitializeAsync(ct);
        var repo = new AutomationRepository(database);
        var now = DateTimeOffset.UtcNow;
        var original = Definition(AutomationScheduleKind.Daily, enabled: true) with { NextRunAt = now.AddMinutes(-1) };
        await repo.UpsertAsync(original, ct);
        var replacement = original with { Instruction = "New saved instruction", NextRunAt = now.AddHours(2) };
        var model = new FakeModelClient("original completed") { BeforeCompletion = () => repo.UpsertAsync(replacement, ct) };

        var result = await new ScheduledTaskRunner(repo, model, new ScheduledTaskScheduleCalculator()).RunDueAsync(now, ct);

        Assert.Equal(new ScheduledTaskBatchResult(1, 1, 1, 0, 0), result);
        Assert.Equal(1, model.CompleteCount);
        Assert.Equal(replacement, Assert.Single(await repo.GetAllAsync(ct)));
        var run = Assert.Single(await repo.GetRunsAsync(original.Id, 5, ct));
        Assert.Equal("original completed", run.Result);
        Assert.Equal(original.NextRunAt, run.ScheduledFor);
        Assert.True(await repo.TryAcquireDueLeaseAsync(replacement, replacement.NextRunAt!.Value,
            replacement.NextRunAt.Value, "new-occurrence", replacement.NextRunAt.Value.AddMinutes(15), ct));
    }

    [Fact]
    public async Task Unchanged_SQLite_due_occurrence_advances_once_and_is_not_replayed()
    {
        var ct = TestContext.Current.CancellationToken;
        using var paths = new ScheduledPaths();
        var database = new SqliteDatabase(paths);
        await database.InitializeAsync(ct);
        var repo = new AutomationRepository(database);
        var now = DateTimeOffset.UtcNow;
        var original = Definition(AutomationScheduleKind.Daily, enabled: true) with { NextRunAt = now.AddMinutes(-1) };
        await repo.UpsertAsync(original, ct);
        var model = new FakeModelClient("completed");
        var runner = new ScheduledTaskRunner(repo, model, new ScheduledTaskScheduleCalculator(TimeZoneInfo.Utc));

        Assert.Equal(new ScheduledTaskBatchResult(1, 1, 1, 0, 0), await runner.RunDueAsync(now, ct));
        Assert.Equal(new ScheduledTaskBatchResult(0, 0, 0, 0, 0), await runner.RunDueAsync(now, ct));
        Assert.True(Assert.Single(await repo.GetAllAsync(ct)).NextRunAt > now);
        Assert.Equal(1, model.CompleteCount);
        Assert.Single(await repo.GetRunsAsync(original.Id, 5, ct));
    }

    [Fact]
    public async Task Actual_SQLite_due_admission_claims_one_current_occurrence_between_two_adapters()
    {
        var ct = TestContext.Current.CancellationToken;
        using var paths = new ScheduledPaths();
        var database = new SqliteDatabase(paths);
        await database.InitializeAsync(ct);
        var left = new AutomationRepository(database);
        var right = new AutomationRepository(database);
        var now = DateTimeOffset.UtcNow;
        var original = Definition(AutomationScheduleKind.Daily, enabled: true) with { NextRunAt = now.AddMinutes(-1) };
        await left.UpsertAsync(original, ct);
        var a = Assert.Single(await left.GetDueAsync(now, ct));
        var b = Assert.Single(await right.GetDueAsync(now, ct));

        var receipts = await Task.WhenAll(
            left.TryAcquireDueLeaseAsync(a, now, now, "left", now.AddMinutes(15), ct),
            right.TryAcquireDueLeaseAsync(b, now, now, "right", now.AddMinutes(15), ct));

        Assert.Single(receipts, claimed => claimed);
    }

    [Fact]
    public async Task Slow_batch_gives_the_claimed_occurrence_a_fresh_lease_without_expanding_the_due_set()
    {
        var ct = TestContext.Current.CancellationToken;
        using var paths = new ScheduledPaths();
        var database = new SqliteDatabase(paths);
        await database.InitializeAsync(ct);
        var owner = new AutomationRepository(database);
        var competitor = new AutomationRepository(database);
        // Reuse the same early batch admission bound after 20 minutes would have passed.
        // A separate worker uses its current clock while the first worker is in flight.
        var claimAt = DateTimeOffset.UtcNow;
        var scannedAt = claimAt.AddMinutes(-20);
        var original = Definition(AutomationScheduleKind.Daily, enabled: true) with { NextRunAt = scannedAt.AddMinutes(-1) };
        var becameDue = Definition(AutomationScheduleKind.Daily, enabled: true) with { NextRunAt = scannedAt.AddMinutes(5) };
        await owner.UpsertAsync(original, ct);
        await owner.UpsertAsync(becameDue, ct);
        IReadOnlyList<AutomationDefinition>? competingDue = null;
        bool? duplicateClaim = null;
        var model = new FakeModelClient("ran once")
        {
            BeforeCompletion = async () =>
            {
                competingDue = await competitor.GetDueAsync(claimAt, ct);
                // An earlier observation for this row must not win the SQLite race either.
                duplicateClaim = await competitor.TryAcquireDueLeaseAsync(original, claimAt, claimAt,
                    "competing-worker", claimAt.AddMinutes(15), ct);
            }
        };
        var runner = new ScheduledTaskRunner(owner, model, new ScheduledTaskScheduleCalculator(TimeZoneInfo.Utc));

        Assert.Equal(new ScheduledTaskBatchResult(1, 1, 1, 0, 0), await runner.RunDueAsync(scannedAt, ct));
        Assert.Equal(becameDue.Id, Assert.Single(competingDue!).Id);
        Assert.False(duplicateClaim);
        Assert.Equal(1, model.CompleteCount);
        Assert.Equal(original.NextRunAt, Assert.Single(await owner.GetRunsAsync(original.Id, 5, ct)).ScheduledFor);
        Assert.Empty(await owner.GetRunsAsync(becameDue.Id, 5, ct));
    }

    [Fact]
    public async Task Atomic_claim_refuses_an_already_expired_lease_or_an_occurrence_now_in_the_future()
    {
        var ct = TestContext.Current.CancellationToken;
        using var paths = new ScheduledPaths();
        var database = new SqliteDatabase(paths);
        await database.InitializeAsync(ct);
        var repository = new AutomationRepository(database);
        var scanned = DateTimeOffset.UtcNow;
        var scheduledFor = scanned.AddMinutes(-1);
        var task = Definition(AutomationScheduleKind.Daily, enabled: true) with { NextRunAt = scheduledFor };
        await repository.UpsertAsync(task, ct);

        Assert.False(await repository.TryAcquireDueLeaseAsync(task, scanned, scanned.AddMinutes(20),
            "expired", scanned.AddMinutes(15), ct));
        Assert.False(await repository.TryAcquireDueLeaseAsync(task, scanned, scheduledFor.AddSeconds(-1),
            "clock-rolled-back", scanned.AddMinutes(15), ct));
        Assert.Equal(task, Assert.Single(await repository.GetDueAsync(scanned, ct)));
        Assert.Empty(await repository.GetRunsAsync(task.Id, 5, ct));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Cancellation_after_an_accepted_result_still_persists_that_success(bool due) => WithSettlementStore(async (_, repository, task) =>
    {
        var ct = TestContext.Current.CancellationToken;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var faults = new SettlementFaults(repository);
        var model = new FakeModelClient("accepted result")
        { BeforeCompletion = () => { request.Cancel(); return Task.CompletedTask; } };
        var runner = new ScheduledTaskRunner(faults, model, new ScheduledTaskScheduleCalculator(TimeZoneInfo.Utc));

        if (due)
            Assert.Equal(new ScheduledTaskBatchResult(1, 1, 1, 0, 0), await runner.RunDueAsync(DateTimeOffset.UtcNow, request.Token));
        else
            Assert.Equal(AutomationRunStatus.Succeeded, (await runner.RunOneAsync(task, DateTimeOffset.UtcNow, request.Token)).Status);

        Assert.True(request.IsCancellationRequested);
        var stored = Assert.Single(await repository.GetRunsAsync(task.Id, 10, ct));
        Assert.Equal(AutomationRunStatus.Succeeded, stored.Status);
        Assert.Equal("accepted result", stored.Result); Assert.Null(stored.Error);
        Assert.Equal(stored, Assert.Single(faults.Attempts));
        Assert.All(faults.SettlementTokens, token => Assert.False(token.CanBeCanceled));
        Assert.Equal(1, model.CompleteCount);
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public Task A_lost_SQLite_commit_acknowledgement_reconciles_the_exact_success(bool due, bool cancellation) => WithSettlementStore(async (_, repository, task) =>
    {
        var ct = TestContext.Current.CancellationToken;
        Exception lostAcknowledgement = cancellation ? new OperationCanceledException("Ack interrupted.") : new IOException("Ack lost.");
        var faults = new SettlementFaults(repository) { AfterSave = (_, _) => Task.FromException(lostAcknowledgement) };
        var model = new FakeModelClient("committed once");
        var runner = new ScheduledTaskRunner(faults, model, new ScheduledTaskScheduleCalculator(TimeZoneInfo.Utc));

        if (due)
            Assert.Equal(new ScheduledTaskBatchResult(1, 1, 1, 0, 0), await runner.RunDueAsync(DateTimeOffset.UtcNow, ct));
        else
            Assert.Equal(AutomationRunStatus.Succeeded, (await runner.RunOneAsync(task, DateTimeOffset.UtcNow, ct)).Status);

        var stored = Assert.Single(await repository.GetRunsAsync(task.Id, 10, ct));
        Assert.Equal(Assert.Single(faults.Attempts), stored);
        Assert.Equal("committed once", stored.Result); Assert.Null(stored.Error);
        Assert.Equal(AutomationRunStatus.Succeeded, stored.Status);
        Assert.Equal(1, faults.ReceiptReads); Assert.Equal(1, model.CompleteCount);
        Assert.True(Assert.Single(await repository.GetAllAsync(ct)).NextRunAt > DateTimeOffset.UtcNow);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task An_unconfirmed_result_is_retained_across_lease_expiry_and_retried_without_execution(bool due) => WithSettlementStore(async (database, repository, task) =>
    {
        var ct = TestContext.Current.CancellationToken;
        var faults = new SettlementFaults(repository)
        { BeforeSave = (_, _) => Task.FromException(new IOException("Store unavailable before commit.")) };
        var model = new FakeModelClient("keep this accepted result");
        var runner = new ScheduledTaskRunner(faults, model, new ScheduledTaskScheduleCalculator(TimeZoneInfo.Utc));
        Task Invoke() => due ? runner.RunDueAsync(DateTimeOffset.UtcNow, ct) : runner.RunOneAsync(task, DateTimeOffset.UtcNow, ct);

        var failure = await Assert.ThrowsAsync<ScheduledTaskSettlementException>(Invoke);
        Assert.Equal(AutomationRunStatus.Succeeded, failure.Run.Status);
        Assert.Equal("keep this accepted result", failure.Run.Result);
        Assert.Empty(await repository.GetRunsAsync(task.Id, 10, ct));
        await ExpireFixtureLeaseAsync(database, task.Id, failure.Run.LeaseToken!, ct);
        Assert.Single(await repository.GetDueAsync(DateTimeOffset.UtcNow, ct));

        var repeated = await Assert.ThrowsAsync<ScheduledTaskSettlementException>(Invoke);
        Assert.Equal(failure.Run, repeated.Run); Assert.Equal(failure.NextRunAt, repeated.NextRunAt);
        Assert.Equal(1, model.CompleteCount);
        faults.BeforeSave = null;
        if (due)
            Assert.Equal(new ScheduledTaskBatchResult(0, 0, 0, 0, 0), await runner.RunDueAsync(DateTimeOffset.UtcNow, ct));
        else
            Assert.Equal(failure.Run, await runner.RunOneAsync(task, DateTimeOffset.UtcNow, ct));

        Assert.Equal(failure.Run, Assert.Single(await repository.GetRunsAsync(task.Id, 10, ct)));
        Assert.Equal(failure.NextRunAt, Assert.Single(await repository.GetAllAsync(ct)).NextRunAt);
        Assert.All(faults.Attempts, run => Assert.Equal(failure.Run, run));
        Assert.Equal(1, model.CompleteCount);
    });

    [Fact]
    public Task Unavailable_receipt_observation_retains_the_run_until_exact_readback_recovers_without_a_second_write() => WithSettlementStore(async (_, repository, task) =>
    {
        var ct = TestContext.Current.CancellationToken;
        var faults = new SettlementFaults(repository)
        {
            AfterSave = (_, _) => Task.FromException(new IOException("Commit acknowledgement unavailable.")),
            ReceiptFailure = new IOException("Receipt read unavailable.")
        };
        var model = new FakeModelClient("already stored");
        var runner = new ScheduledTaskRunner(faults, model, new ScheduledTaskScheduleCalculator(TimeZoneInfo.Utc));
        var failure = await Assert.ThrowsAsync<ScheduledTaskSettlementException>(() => runner.RunOneAsync(task, DateTimeOffset.UtcNow, ct));
        Assert.Equal(failure.Run, Assert.Single(await repository.GetRunsAsync(task.Id, 10, ct)));
        faults.ReceiptFailure = null;

        Assert.Equal(failure.Run, await runner.RunOneAsync(task, DateTimeOffset.UtcNow, ct));
        Assert.Single(faults.Attempts); Assert.Equal(1, model.CompleteCount);
    });

    [Fact]
    public Task Matching_terminal_history_does_not_confirm_settlement_until_its_original_lease_is_released() => WithSettlementStore(async (_, repository, task) =>
    {
        var ct = TestContext.Current.CancellationToken;
        var faults = new SettlementFaults(repository)
        {
            BeforeSave = async (run, _) =>
            {
                // This existing method writes history but deliberately does not
                // advance the definition or release its execution lease.
                await repository.SuspendRunAsync(run, ct);
                throw new IOException("Only the history row was saved.");
            }
        };
        var model = new FakeModelClient("accepted result with unsettled lease");
        var runner = new ScheduledTaskRunner(faults, model, new ScheduledTaskScheduleCalculator(TimeZoneInfo.Utc));

        var failure = await Assert.ThrowsAsync<ScheduledTaskSettlementException>(() => runner.RunOneAsync(task, DateTimeOffset.UtcNow, ct));
        var historical = await repository.ReadRunSettlementAsync(failure.Run.Id, ct);
        Assert.Equal(failure.Run, historical?.Run); Assert.True(historical!.OriginalLeaseHeld);
        Assert.Equal(task.NextRunAt, Assert.Single(await repository.GetAllAsync(ct)).NextRunAt);
        faults.BeforeSave = null;

        Assert.Equal(failure.Run, await runner.RunOneAsync(task, DateTimeOffset.UtcNow, ct));
        Assert.False((await repository.ReadRunSettlementAsync(failure.Run.Id, ct))!.OriginalLeaseHeld);
        Assert.Equal(failure.NextRunAt, Assert.Single(await repository.GetAllAsync(ct)).NextRunAt);
        Assert.Equal(failure.Run, Assert.Single(await repository.GetRunsAsync(task.Id, 10, ct)));
        Assert.Equal(2, faults.Attempts.Count); Assert.Equal(1, model.CompleteCount);
    });

    [Fact]
    public Task Contradictory_history_for_one_execution_lease_cannot_be_hidden_by_an_exact_ID_read() => WithSettlementStore(async (_, repository, task) =>
    {
        var ct = TestContext.Current.CancellationToken;
        var faults = new SettlementFaults(repository)
        {
            AfterSave = async (run, _) =>
            {
                // Represent the contradictory rows older completion code could
                // produce after losing acknowledgement of a successful commit.
                await repository.SuspendRunAsync(run with
                { Id = Guid.NewGuid(), Status = AutomationRunStatus.Failed, Result = null, Error = "Older false failure" }, ct);
                throw new IOException("Acknowledgement lost with contradictory legacy history.");
            }
        };
        var model = new FakeModelClient("accepted original result");
        var runner = new ScheduledTaskRunner(faults, model, new ScheduledTaskScheduleCalculator(TimeZoneInfo.Utc));
        var failure = await Assert.ThrowsAsync<ScheduledTaskSettlementException>(() => runner.RunOneAsync(task, DateTimeOffset.UtcNow, ct));
        Assert.Equal(AutomationRunStatus.Succeeded, failure.Run.Status);
        Assert.Equal(2, (await repository.GetRunsAsync(task.Id, 10, ct)).Count);
        faults.AfterSave = null;
        var repeated = await Assert.ThrowsAsync<ScheduledTaskSettlementException>(() => runner.RunOneAsync(task, DateTimeOffset.UtcNow, ct));
        Assert.Equal(failure.Run, repeated.Run); Assert.Single(faults.Attempts); Assert.Equal(1, model.CompleteCount);
    });

    [Fact]
    public Task Concurrent_pending_retries_share_the_original_result_instead_of_queueing_another_execution() => WithSettlementStore(async (_, repository, task) =>
    {
        var ct = TestContext.Current.CancellationToken;
        var faults = new SettlementFaults(repository)
        { BeforeSave = (_, _) => Task.FromException(new IOException("Initial save unavailable.")) };
        var model = new FakeModelClient("single execution");
        var runner = new ScheduledTaskRunner(faults, model, new ScheduledTaskScheduleCalculator(TimeZoneInfo.Utc));
        var failure = await Assert.ThrowsAsync<ScheduledTaskSettlementException>(() => runner.RunOneAsync(task, DateTimeOffset.UtcNow, ct));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        faults.BeforeSave = async (_, _) => { entered.TrySetResult(); await release.Task.WaitAsync(ct); };
        var first = runner.RunOneAsync(task, DateTimeOffset.UtcNow, ct);
        Task<AutomationRun>? second = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
            second = runner.RunOneAsync(task, DateTimeOffset.UtcNow, ct);
            Assert.False(second.IsCompleted);
            release.TrySetResult();
            var results = await Task.WhenAll(first, second);
            Assert.All(results, run => Assert.Equal(failure.Run, run));
            Assert.Equal(1, model.CompleteCount); Assert.Equal(2, faults.Attempts.Count);
            Assert.Equal(failure.Run, Assert.Single(await repository.GetRunsAsync(task.Id, 10, ct)));
        }
        finally
        {
            release.TrySetResult();
            if (second is not null) await Task.WhenAll(first, second); else await first;
        }
    });

    [Theory]
    [InlineData("result")]
    [InlineData("status")]
    [InlineData("lease")]
    [InlineData("metadata")]
    public Task A_matching_run_ID_with_conflicting_SQLite_evidence_is_never_a_success_receipt(string difference) => WithSettlementStore(async (_, repository, task) =>
    {
        var ct = TestContext.Current.CancellationToken;
        AutomationRun? conflicting = null;
        var faults = new SettlementFaults(repository)
        {
            BeforeSave = async (run, next) =>
            {
                conflicting = ChangeRunEvidence(run, difference);
                await repository.CompleteRunAsync(conflicting, next, ct);
                throw new IOException("An unrelated or conflicting receipt was observed.");
            }
        };
        var model = new FakeModelClient("actual accepted result");
        var runner = new ScheduledTaskRunner(faults, model, new ScheduledTaskScheduleCalculator(TimeZoneInfo.Utc));

        var failure = await Assert.ThrowsAsync<ScheduledTaskSettlementException>(() => runner.RunOneAsync(task, DateTimeOffset.UtcNow, ct));
        Assert.Equal("actual accepted result", failure.Run.Result);
        Assert.Equal(AutomationRunStatus.Succeeded, failure.Run.Status);
        Assert.NotEqual(conflicting, failure.Run);
        faults.BeforeSave = null;
        var again = await Assert.ThrowsAsync<ScheduledTaskSettlementException>(() => runner.RunOneAsync(task, DateTimeOffset.UtcNow, ct));
        Assert.Equal(failure.Run, again.Run);
        Assert.Equal(conflicting, (await repository.ReadRunSettlementAsync(failure.Run.Id, ct))?.Run);
        Assert.Single(faults.Attempts); Assert.Equal(1, model.CompleteCount);
    });

    [Fact]
    public Task Actual_executor_cancellation_still_records_one_cancelled_outcome() => WithSettlementStore(async (_, repository, task) =>
    {
        var ct = TestContext.Current.CancellationToken;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var model = new FakeModelClient("not accepted")
        {
            BeforeCompletion = () => { request.Cancel(); return Task.CompletedTask; },
            Failure = new OperationCanceledException(request.Token)
        };
        var runner = new ScheduledTaskRunner(repository, model, new ScheduledTaskScheduleCalculator(TimeZoneInfo.Utc));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.RunOneAsync(task, DateTimeOffset.UtcNow, request.Token));
        var stored = Assert.Single(await repository.GetRunsAsync(task.Id, 10, ct));
        Assert.Equal(AutomationRunStatus.Cancelled, stored.Status); Assert.Null(stored.Result);
        Assert.Equal(1, model.CompleteCount);
    });

    [Fact]
    public Task Schedule_preparation_failure_retains_the_accepted_result_and_blocks_reexecution() => WithSettlementStore(async (_, repository, task) =>
    {
        var ct = TestContext.Current.CancellationToken;
        task = task with { ScheduleJson = "{" };
        await repository.UpsertAsync(task, ct);
        var model = new FakeModelClient("execution already accepted");
        var runner = new ScheduledTaskRunner(repository, model, new ScheduledTaskScheduleCalculator(TimeZoneInfo.Utc));
        var first = await Assert.ThrowsAsync<ScheduledTaskSettlementException>(() => runner.RunOneAsync(task, DateTimeOffset.UtcNow, ct));
        var again = await Assert.ThrowsAsync<ScheduledTaskSettlementException>(() => runner.RunOneAsync(task, DateTimeOffset.UtcNow, ct));
        Assert.Equal(first.Run, again.Run); Assert.Equal(AutomationRunStatus.Succeeded, first.Run.Status);
        Assert.Equal("execution already accepted", first.Run.Result); Assert.Equal(1, model.CompleteCount);
        Assert.Empty(await repository.GetRunsAsync(task.Id, 10, ct));
    });

    [Theory]
    [InlineData("disable")]
    [InlineData("reschedule")]
    [InlineData("edit")]
    [InlineData("enable")]
    public Task Held_manual_execution_keeps_newer_saved_schedule_choices_and_releases_only_its_original_lease(string change) => WithSettlementStore(async (_, repository, task) =>
    {
        var ct = TestContext.Current.CancellationToken;
        if (change == "enable")
        {
            task = task with { IsEnabled = false, NextRunAt = DateTimeOffset.UtcNow.AddHours(2) };
            await repository.UpsertAsync(task, ct);
        }
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var model = new FakeModelClient("original manual execution finished")
        { BeforeCompletion = async () => { entered.TrySetResult(); await release.Task.WaitAsync(ct); } };
        var runner = new ScheduledTaskRunner(repository, model, new ScheduledTaskScheduleCalculator(TimeZoneInfo.Utc));
        var requestedAt = DateTimeOffset.UtcNow;
        var running = runner.RunOneAsync(task, requestedAt, ct);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
            // Keep UpdatedAt fixed so the actual stored fingerprint, not a clock
            // assumption, must preserve these edits.
            var changed = change switch
            {
                "disable" => task with { IsEnabled = false, NextRunAt = null },
                "reschedule" => task with { NextRunAt = requestedAt.AddDays(2) },
                "edit" => task with { Instruction = "New saved instruction" },
                _ => task with { IsEnabled = true }
            };
            await repository.UpsertAsync(changed, ct);
            release.TrySetResult();
            var run = await running;

            Assert.Equal(AutomationRunStatus.Succeeded, run.Status);
            Assert.Equal("original manual execution finished", run.Result);
            Assert.Equal(requestedAt, run.ScheduledFor);
            Assert.Equal(changed, Assert.Single(await repository.GetAllAsync(ct)));
            Assert.Equal(run, Assert.Single(await repository.GetRunsAsync(task.Id, 10, ct)));
            Assert.False((await repository.ReadRunSettlementAsync(run.Id, ct))!.OriginalLeaseHeld);
            Assert.True(await repository.TryAcquireLeaseAsync(task.Id, "next-owner", DateTimeOffset.UtcNow.AddMinutes(15), ct));
            Assert.Equal(1, model.CompleteCount);
        }
        finally { release.TrySetResult(); await running; }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Observed_manual_completion_requires_the_same_definition_and_a_run_lease(bool wrongDefinition) => WithSettlementStore(async (_, repository, task) =>
    {
        var ct = TestContext.Current.CancellationToken;
        var run = FinishedRun(task, "original-lease");
        run = wrongDefinition ? run with { AutomationId = Guid.NewGuid() } : run with { LeaseToken = null };

        await Assert.ThrowsAsync<InvalidOperationException>(() => repository.CompleteObservedRunAsync(task, run, DateTimeOffset.UtcNow.AddHours(1), ct));

        Assert.Empty(await repository.GetRunsAsync(task.Id, 10, ct));
        Assert.Equal(task, Assert.Single(await repository.GetAllAsync(ct)));
    });

    [Fact]
    public Task Exact_SQLite_settlement_replay_is_atomic_and_cannot_change_a_new_schedule_or_newer_lease() => WithSettlementStore(async (database, repository, task) =>
    {
        var ct = TestContext.Current.CancellationToken;
        var now = DateTimeOffset.UtcNow;
        Assert.True(await repository.TryAcquireDueLeaseAsync(task, now, now, "original-lease", now.AddMinutes(15), ct));
        var run = FinishedRun(task, "original-lease"); var next = now.AddHours(1);
        var other = new AutomationRepository(database);
        await Task.WhenAll(repository.CompleteDueRunAsync(task, run, next, ct), other.CompleteDueRunAsync(task, run, next, ct));
        Assert.Equal(run, Assert.Single(await repository.GetRunsAsync(task.Id, 10, ct)));

        var changed = task with { Instruction = "New saved instruction", NextRunAt = now.AddDays(2), UpdatedAt = now.AddTicks(1) };
        await repository.UpsertAsync(changed, ct);
        Assert.True(await other.TryAcquireLeaseAsync(task.Id, "newer-lease", now.AddMinutes(30), ct));
        await repository.CompleteDueRunAsync(task, run, next, ct);

        Assert.Equal(changed, Assert.Single(await repository.GetAllAsync(ct)));
        var observed = await repository.ReadRunSettlementAsync(run.Id, ct);
        Assert.Equal(run, observed?.Run); Assert.False(observed!.OriginalLeaseHeld);
        Assert.False(await repository.TryAcquireLeaseAsync(task.Id, "must-not-replace-newer", now.AddMinutes(40), ct));
    });

    [Theory]
    [InlineData("id")]
    [InlineData("definition")]
    [InlineData("lease")]
    [InlineData("result")]
    [InlineData("status")]
    [InlineData("timestamp")]
    [InlineData("metadata")]
    public Task Conflicting_SQLite_run_or_lease_reuse_is_rejected_without_overwriting_evidence(string difference) => WithSettlementStore(async (_, repository, task) =>
    {
        var ct = TestContext.Current.CancellationToken;
        var now = DateTimeOffset.UtcNow;
        Assert.True(await repository.TryAcquireLeaseAsync(task.Id, "original-lease", now.AddMinutes(15), ct));
        var run = FinishedRun(task, "original-lease");
        await repository.CompleteRunAsync(run, now.AddHours(1), ct);
        var before = Assert.Single(await repository.GetAllAsync(ct));
        Assert.True(await repository.TryAcquireLeaseAsync(task.Id, "newer-lease", now.AddMinutes(30), ct));

        await Assert.ThrowsAsync<InvalidOperationException>(() => repository.CompleteRunAsync(ChangeRunEvidence(run, difference), now.AddYears(1), ct));

        Assert.Equal(run, Assert.Single(await repository.GetRunsAsync(task.Id, 10, ct)));
        Assert.Equal(before, Assert.Single(await repository.GetAllAsync(ct)));
        Assert.False(await repository.TryAcquireLeaseAsync(task.Id, "must-not-replace-newer", now.AddMinutes(40), ct));
    });

    [Fact]
    public Task SQLite_update_failure_rolls_back_the_run_insert_and_exact_retry_commits_once() => WithSettlementStore(async (database, repository, task) =>
    {
        var ct = TestContext.Current.CancellationToken;
        var now = DateTimeOffset.UtcNow;
        Assert.True(await repository.TryAcquireLeaseAsync(task.Id, "original-lease", now.AddMinutes(15), ct));
        var run = FinishedRun(task, "original-lease"); var next = now.AddHours(1);
        await FixtureSqlAsync(database, """
            CREATE TRIGGER reject_result_settlement BEFORE UPDATE OF next_run_at ON automations
            BEGIN SELECT RAISE(ABORT, 'fixture rejected definition settlement'); END;
            """, ct);

        await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() => repository.CompleteDueRunAsync(task, run, next, ct));
        Assert.Null(await repository.ReadRunSettlementAsync(run.Id, ct));
        Assert.Equal(task, Assert.Single(await repository.GetAllAsync(ct)));
        Assert.False(await repository.TryAcquireLeaseAsync(task.Id, "must-not-release-original", now.AddMinutes(30), ct));

        await FixtureSqlAsync(database, "DROP TRIGGER reject_result_settlement;", ct);
        await repository.CompleteDueRunAsync(task, run, next, ct);
        Assert.Equal(run, Assert.Single(await repository.GetRunsAsync(task.Id, 10, ct)));
        Assert.Equal(next, Assert.Single(await repository.GetAllAsync(ct)).NextRunAt);
    });

    private sealed class ScheduledPaths : IAppPaths, IDisposable
    {
        public string DataDirectory { get; } = Directory.CreateTempSubdirectory("9to1-due-automation-").FullName;
        public string DatabasePath => Path.Combine(DataDirectory, "store.db");
        public string BrowserProfileDirectory => Path.Combine(DataDirectory, "browser");
        public string AttachmentsDirectory => Path.Combine(DataDirectory, "attachments");
        public string LogsDirectory => Path.Combine(DataDirectory, "logs");
        public string LegacyStatePath => Path.Combine(DataDirectory, "legacy.json");
        public void Dispose() => Directory.Delete(DataDirectory, recursive: true);
    }

    private static async Task WithSettlementStore(Func<SqliteDatabase, AutomationRepository, AutomationDefinition, Task> action)
    {
        var ct = TestContext.Current.CancellationToken;
        using var paths = new ScheduledPaths();
        var database = new SqliteDatabase(paths);
        await database.InitializeAsync(ct);
        var repository = new AutomationRepository(database);
        var task = Definition(AutomationScheduleKind.Hourly, enabled: true) with { NextRunAt = DateTimeOffset.UtcNow.AddMinutes(-1) };
        await repository.UpsertAsync(task, ct);
        await action(database, repository, task);
    }

    private static AutomationRun FinishedRun(AutomationDefinition task, string lease)
    {
        var now = DateTimeOffset.UtcNow;
        return new AutomationRun(Guid.NewGuid(), task.Id, AutomationRunStatus.Succeeded, task.NextRunAt!.Value,
            now.AddSeconds(-1), now, "Original result", null, lease)
        {
            Revision = 7, DefinitionRevision = 3, PinnedGraph = new AutomationGraphBinding(Guid.NewGuid(), 4),
            AdmissionSnapshotJson = "{\"snapshot\":\"retained\"}",
            ContinuationDescriptorJson = "{\"completed\":true}",
            Details = new AutomationRunDetails(Guid.NewGuid(), "event", "{}", "{\"accepted\":true}", "[]", null, "[]", "[]", Guid.NewGuid())
        };
    }

    private static AutomationRun ChangeRunEvidence(AutomationRun run, string difference) => difference switch
    {
        "id" => run with { Id = Guid.NewGuid() },
        "definition" => run with { AutomationId = Guid.NewGuid() },
        "lease" => run with { LeaseToken = "another-execution-lease" },
        "result" => run with { Result = "Another result" },
        "status" => run with { Status = AutomationRunStatus.Failed, Result = null, Error = "Different outcome" },
        "timestamp" => run with { CompletedAt = run.CompletedAt!.Value.AddTicks(1) },
        "metadata" => run with { Revision = run.Revision + 1, AdmissionSnapshotJson = "{\"different\":true}" },
        _ => throw new ArgumentOutOfRangeException(nameof(difference))
    };

    private static async Task ExpireFixtureLeaseAsync(SqliteDatabase database, Guid taskId, string lease, CancellationToken ct)
    {
        await using var connection = await database.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE automations SET lease_until=$expired WHERE id=$id AND lease_token=$lease;";
        command.Parameters.AddWithValue("$expired", DateTimeOffset.UtcNow.AddMinutes(-1).ToString("O"));
        command.Parameters.AddWithValue("$id", taskId.ToString());
        command.Parameters.AddWithValue("$lease", lease);
        Assert.Equal(1, await command.ExecuteNonQueryAsync(ct));
    }

    private static async Task FixtureSqlAsync(SqliteDatabase database, string sql, CancellationToken ct)
    {
        await using var connection = await database.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(ct);
    }

    // Only failure/acknowledgement timing is substituted. Lease comparisons,
    // transactions, full receipt reads and persisted history use actual SQLite.
    private sealed class SettlementFaults(AutomationRepository actual)
        : IAutomationRepository, IAutomationDueRunOwner, IAutomationRunSettlementReader, IAutomationObservedRunSettlementOwner
    {
        internal Func<AutomationRun, DateTimeOffset?, Task>? BeforeSave { get; set; }
        internal Func<AutomationRun, DateTimeOffset?, Task>? AfterSave { get; set; }
        internal Exception? ReceiptFailure { get; set; }
        internal List<AutomationRun> Attempts { get; } = [];
        internal List<CancellationToken> SettlementTokens { get; } = [];
        internal int ReceiptReads { get; private set; }
        public Task<IReadOnlyList<AutomationDefinition>> GetAllAsync(CancellationToken token) => actual.GetAllAsync(token);
        public Task<IReadOnlyList<AutomationDefinition>> GetDueAsync(DateTimeOffset now, CancellationToken token) => actual.GetDueAsync(now, token);
        public Task UpsertAsync(AutomationDefinition definition, CancellationToken token) => actual.UpsertAsync(definition, token);
        public Task DeleteAsync(Guid id, CancellationToken token) => actual.DeleteAsync(id, token);
        public Task<bool> TryAcquireLeaseAsync(Guid id, string lease, DateTimeOffset until, CancellationToken token) =>
            actual.TryAcquireLeaseAsync(id, lease, until, token);
        public Task<bool> TryAcquireDueLeaseAsync(AutomationDefinition observed, DateTimeOffset dueAt, DateTimeOffset claimingAt,
            string lease, DateTimeOffset until, CancellationToken token) => actual.TryAcquireDueLeaseAsync(observed, dueAt, claimingAt, lease, until, token);
        public Task CompleteRunAsync(AutomationRun run, DateTimeOffset? next, CancellationToken token) =>
            SettleAsync(run, next, token, () => actual.CompleteRunAsync(run, next, token));
        public Task CompleteDueRunAsync(AutomationDefinition observed, AutomationRun run, DateTimeOffset? next, CancellationToken token) =>
            SettleAsync(run, next, token, () => actual.CompleteDueRunAsync(observed, run, next, token));
        public Task CompleteObservedRunAsync(AutomationDefinition observed, AutomationRun run, DateTimeOffset? next, CancellationToken token) =>
            SettleAsync(run, next, token, () => actual.CompleteObservedRunAsync(observed, run, next, token));
        private async Task SettleAsync(AutomationRun run, DateTimeOffset? next, CancellationToken token, Func<Task> complete)
        {
            Attempts.Add(run); SettlementTokens.Add(token);
            if (BeforeSave is not null) await BeforeSave(run, next);
            await complete();
            if (AfterSave is not null) await AfterSave(run, next);
        }
        public Task<IReadOnlyList<AutomationRun>> GetRunsAsync(Guid id, int count, CancellationToken token) => actual.GetRunsAsync(id, count, token);
        public Task<AutomationRunSettlementObservation?> ReadRunSettlementAsync(Guid runId, CancellationToken token)
        {
            ReceiptReads++;
            return ReceiptFailure is { } failure ? Task.FromException<AutomationRunSettlementObservation?>(failure) : actual.ReadRunSettlementAsync(runId, token);
        }
    }

    private sealed class DueReadBarrier(AutomationRepository actual, Func<Task> afterRead)
        : IAutomationRepository, IAutomationDueRunOwner
    {
        public Task<IReadOnlyList<AutomationDefinition>> GetAllAsync(CancellationToken token) => actual.GetAllAsync(token);
        public async Task<IReadOnlyList<AutomationDefinition>> GetDueAsync(DateTimeOffset now, CancellationToken token)
        {
            var observed = await actual.GetDueAsync(now, token);
            await afterRead();
            return observed;
        }
        public Task UpsertAsync(AutomationDefinition definition, CancellationToken token) => actual.UpsertAsync(definition, token);
        public Task DeleteAsync(Guid id, CancellationToken token) => actual.DeleteAsync(id, token);
        public Task<bool> TryAcquireLeaseAsync(Guid id, string leaseToken, DateTimeOffset expires, CancellationToken token) =>
            actual.TryAcquireLeaseAsync(id, leaseToken, expires, token);
        public Task<bool> TryAcquireDueLeaseAsync(AutomationDefinition observed, DateTimeOffset dueAt, DateTimeOffset claimingAt, string leaseToken,
            DateTimeOffset expires, CancellationToken token) => actual.TryAcquireDueLeaseAsync(observed, dueAt, claimingAt, leaseToken, expires, token);
        public Task CompleteRunAsync(AutomationRun run, DateTimeOffset? next, CancellationToken token) => actual.CompleteRunAsync(run, next, token);
        public Task CompleteDueRunAsync(AutomationDefinition observed, AutomationRun run, DateTimeOffset? next, CancellationToken token) =>
            actual.CompleteDueRunAsync(observed, run, next, token);
        public Task<IReadOnlyList<AutomationRun>> GetRunsAsync(Guid id, int count, CancellationToken token) => actual.GetRunsAsync(id, count, token);
    }

    private static AutomationDefinition Definition(AutomationScheduleKind kind, bool enabled)
    {
        var now = DateTimeOffset.UtcNow;
        var schedule = ScheduledTaskScheduleComposer.Compose(
            kind,
            new ScheduledTaskScheduleDraft(now.AddHours(1), new TimeOnly(8, 0), DayOfWeek.Monday, 1, 60));
        return new AutomationDefinition(
            Guid.NewGuid(),
            "Release watch",
            HavenMode.Chat,
            "Check whether the release is available.",
            kind,
            schedule,
            enabled ? now.AddHours(1) : null,
            null,
            enabled,
            now,
            now);
    }

    private sealed class FakeModelClient(string response) : IOllamaClient
    {
        public Exception? Failure { get; init; }
        public Func<Task>? BeforeCompletion { get; init; }
        public int CompleteCount { get; private set; }

        public Task<bool> IsAvailableAsync(CancellationToken cancellationToken) => Task.FromResult(true);

        public Task<IReadOnlyList<ModelDescriptor>> GetModelsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ModelDescriptor>>([new ModelDescriptor(
                "qwen-test", 1, "qwen", "test", "test",
                new HashSet<ToolCapability> { ToolCapability.Text }, DateTimeOffset.UtcNow)]);

        public async IAsyncEnumerable<string> StreamChatAsync(
            OllamaChatRequest request,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.CompletedTask;
            yield return response;
        }

        public async Task<string> CompleteAsync(OllamaChatRequest request, CancellationToken cancellationToken)
        {
            CompleteCount++;
            if (BeforeCompletion is not null) await BeforeCompletion();
            if (Failure is not null) throw Failure;
            return response;
        }

        public Task<OllamaToolResponse> ChatWithToolsAsync(OllamaToolRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(new OllamaToolResponse(response, []));
    }

    private sealed class MemoryAutomationRepository : IAutomationRepository
    {
        private readonly HashSet<Guid> _leases = [];
        public Dictionary<Guid, AutomationDefinition> Definitions { get; } = [];
        public List<AutomationRun> Runs { get; } = [];

        public Task<IReadOnlyList<AutomationDefinition>> GetAllAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<AutomationDefinition>>(Definitions.Values.ToArray());

        public Task<IReadOnlyList<AutomationDefinition>> GetDueAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<AutomationDefinition>>(Definitions.Values
                .Where(item => item.IsEnabled && item.NextRunAt <= now)
                .ToArray());

        public Task UpsertAsync(AutomationDefinition automation, CancellationToken cancellationToken)
        {
            Definitions[automation.Id] = automation;
            return Task.CompletedTask;
        }

        public Task DeleteAsync(Guid id, CancellationToken cancellationToken)
        {
            Definitions.Remove(id);
            return Task.CompletedTask;
        }

        public Task<bool> TryAcquireLeaseAsync(Guid automationId, string leaseToken, DateTimeOffset leaseUntil, CancellationToken cancellationToken) =>
            Task.FromResult(_leases.Add(automationId));

        public Task CompleteRunAsync(AutomationRun run, DateTimeOffset? nextRunAt, CancellationToken cancellationToken)
        {
            Runs.Add(run);
            _leases.Remove(run.AutomationId);
            if (Definitions.TryGetValue(run.AutomationId, out var definition))
                Definitions[run.AutomationId] = definition with { NextRunAt = nextRunAt };
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<AutomationRun>> GetRunsAsync(Guid automationId, int limit, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<AutomationRun>>(Runs.Where(item => item.AutomationId == automationId).Take(limit).ToArray());
    }
}
