using System.Text.Json;
using System.Text.Json.Nodes;
using Haven.Application;
using Haven.Core;
using Microsoft.Data.Sqlite;

namespace Haven.Infrastructure.Tests;

public sealed class TaskExecutionRepositoryTests : IDisposable
{
    private readonly TestPaths paths = new();

    [Fact]
    public async Task Exact_full_steering_and_application_observation_survive_SQLite_roundtrip_and_stale_write_refusal()
    {
        var database = await DatabaseAsync();
        var repository = new TaskExecutionRepository(database);
        var coordinator = new TaskExecutionCoordinator(repository, new Sink());
        var token = CancellationToken.None;
        var task = await coordinator.BeginAsync(Guid.NewGuid(), Guid.NewGuid(), "stored steering work",
            TaskExecutionDurability.PersistedPlan, [], token);
        var input = "  exact user instruction\npassword=fictional-storage-value\n" + new string('x', 1500) + "\nfinal requirement  ";
        var received = await coordinator.SubmitFollowUpAsync(task.TaskId, input, TaskFollowUpMode.Steer, null, null, token);
        var independent = new TaskExecutionRepository(new SqliteDatabase(paths));
        var loaded = Assert.IsType<TaskExecutionSnapshot>(await independent.GetAsync(task.TaskId, token));
        var steer = Assert.Single(loaded.Steers);
        Assert.Equal(input, steer.Instruction);
        Assert.Equal(task.ContextId, steer.ContextId);
        Assert.Equal(received.Snapshot.PersistenceRevision, steer.ReceivedRevision);
        Assert.Equal(SteerInstructionState.Received, steer.State);
        Assert.Null(steer.Application);
        // This storage-only observation is a fixture value, not an issued response grant.
        var application = new SteerInstructionApplication(Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow);
        var applied = loaded with
        {
            PersistenceRevision = loaded.PersistenceRevision + 1,
            Steers = [steer with { State = SteerInstructionState.Applied, Application = application }]
        };
        await repository.UpsertAsync(applied, token);
        await Assert.ThrowsAsync<TaskExecutionRevisionConflictException>(() => independent.UpsertAsync(loaded with
            { PersistenceRevision = applied.PersistenceRevision }, token));
        var current = Assert.IsType<TaskExecutionSnapshot>(await independent.GetAsync(task.TaskId, token));
        var stored = Assert.Single(current.Steers);
        Assert.Equal(input, stored.Instruction);
        Assert.Equal(application, stored.Application);
        Assert.Equal(SteerInstructionState.Applied, stored.State);
        Assert.Equal(task.ExecutionId, current.ExecutionId);
    }

    [Fact]
    public async Task Exact_queued_text_survives_SQLite_reopen_and_edits_without_entering_public_status()
    {
        var database = await DatabaseAsync();
        var repository = new TaskExecutionRepository(database);
        var coordinator = new TaskExecutionCoordinator(repository, new Sink());
        var observations = new List<TaskExecutionSnapshot>();
        coordinator.SnapshotChanged += (_, snapshot) => observations.Add(snapshot);
        var task = await coordinator.BeginAsync(Guid.NewGuid(), Guid.NewGuid(), "saved queue metadata",
            TaskExecutionDurability.PersistedPlan, [], CancellationToken.None);
        var instruction = "  Keep the complete queued text.\n" + new string('q', 1800) + "\nViolet orchard final requirement.  ";
        var accepted = await coordinator.SubmitFollowUpAsync(task.TaskId, instruction, TaskFollowUpMode.Queue,
            null, null, CancellationToken.None);
        var reopened = new TaskExecutionRepository(new SqliteDatabase(paths));
        var before = Assert.IsType<TaskExecutionSnapshot>(await reopened.GetAsync(task.TaskId, CancellationToken.None));
        var saved = Assert.Single(before.Queue);
        Assert.Equal(instruction, saved.Input!.Instruction);
        Assert.Equal(1, saved.Input.Schema);
        Assert.Equal(task.ContextId, saved.Input.ContextId);
        Assert.Null(saved.Input.BranchId);
        Assert.Equal(1, saved.Input.Revision);
        Assert.DoesNotContain("Violet orchard final requirement", saved.Summary, StringComparison.Ordinal);
        Assert.All(observations.SelectMany(value => value.Queue), row => Assert.Null(row.Input));
        var display = TaskExecutionProjection.ForDisplay(accepted);
        Assert.Null(display.QueuedTask!.Input);
        Assert.Null(Assert.Single(display.Snapshot.Queue).Input);
        Assert.DoesNotContain("Violet orchard final requirement", JsonSerializer.Serialize(display), StringComparison.Ordinal);

        var edit = "  Replacement queue message.\n" + new string('e', 2200) + "\nPreserve this exact ending.  ";
        var edited = await coordinator.EditQueuedAsync(task.TaskId, saved.TaskId, edit, null, CancellationToken.None);
        Assert.Equal(2, edited.Input!.Revision);
        Assert.Equal(edit, edited.Input.Instruction);
        await Assert.ThrowsAsync<TaskExecutionRevisionConflictException>(() => reopened.UpsertAsync(before with
            { PersistenceRevision = before.PersistenceRevision + 1 }, CancellationToken.None));
        var retained = Assert.Single((await reopened.GetAsync(task.TaskId, CancellationToken.None))!.Queue);
        Assert.Equal(edit, retained.Input!.Instruction);
        Assert.Equal(2, retained.Input.Revision);
        using var payload = JsonDocument.Parse(await PhysicalPayloadAsync(database, task.TaskId));
        Assert.Equal(edit, Assert.Single(payload.RootElement.GetProperty("queue").EnumerateArray())
            .GetProperty("input").GetProperty("instruction").GetString());
    }

    [Fact]
    public async Task Legacy_queued_summary_stays_inspectable_and_cannot_reconstruct_a_steering_instruction()
    {
        var database = await DatabaseAsync();
        var repository = new TaskExecutionRepository(database);
        var original = Snapshot();
        await repository.UpsertAsync(original, CancellationToken.None);
        var coordinator = new TaskExecutionCoordinator(repository, new Sink());
        var before = await PhysicalPayloadAsync(database, original.TaskId);
        using (var payload = JsonDocument.Parse(before))
            Assert.False(Assert.Single(payload.RootElement.GetProperty("queue").EnumerateArray()).TryGetProperty("input", out _));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => coordinator.PromoteQueuedToSteerAsync(
            original.TaskId, original.Queue[0].TaskId, null, CancellationToken.None));
        Assert.Contains("no complete original input", error.Message, StringComparison.Ordinal);
        Assert.Equal(before, await PhysicalPayloadAsync(database, original.TaskId));
        var edited = await coordinator.EditQueuedAsync(original.TaskId, original.Queue[0].TaskId,
            "An explicitly edited legacy display summary", null, CancellationToken.None);
        Assert.Null(edited.Input);
        await Assert.ThrowsAsync<InvalidOperationException>(() => coordinator.PromoteQueuedToSteerAsync(
            original.TaskId, edited.TaskId, null, CancellationToken.None));
        var retained = (await repository.GetAsync(original.TaskId, CancellationToken.None))!;
        Assert.Null(Assert.Single(retained.Queue).Input);
        Assert.Empty(retained.Steers);
    }

    [Fact]
    public async Task Oversized_queued_input_is_refused_before_SQLite_effect_and_an_existing_edit_is_preserved()
    {
        var database = await DatabaseAsync();
        var repository = new TaskExecutionRepository(database);
        var coordinator = new TaskExecutionCoordinator(repository, new Sink());
        var task = await coordinator.BeginAsync(Guid.NewGuid(), Guid.NewGuid(), "bounded metadata queue",
            TaskExecutionDurability.PersistedPlan, [], CancellationToken.None);
        var before = await PhysicalPayloadAsync(database, task.TaskId);
        var oversized = new string('x', TaskExecutionCoordinator.MaximumQueuedTextLength + 1);
        var actual = coordinator.SubmitFollowUpAsync(task.TaskId, oversized, TaskFollowUpMode.Queue, null, null, CancellationToken.None);
        var refusal = await Assert.ThrowsAsync<ArgumentException>(() => actual);
        Assert.True(coordinator.IsAcknowledgedOriginalFollowUpInputRefusal(actual));
        Assert.False(coordinator.IsAcknowledgedOriginalFollowUpInputRefusal(Task.FromException<FollowUpDecision>(refusal)));
        Assert.Equal(before, await PhysicalPayloadAsync(database, task.TaskId));
        var accepted = await coordinator.SubmitFollowUpAsync(task.TaskId, "Keep the original saved message.", TaskFollowUpMode.Queue,
            null, null, CancellationToken.None);
        var saved = await PhysicalPayloadAsync(database, task.TaskId);
        await Assert.ThrowsAsync<ArgumentException>(() => coordinator.EditQueuedAsync(task.TaskId,
            accepted.QueuedTask!.TaskId, oversized, null, CancellationToken.None));
        Assert.Equal(saved, await PhysicalPayloadAsync(database, task.TaskId));
    }

    [Fact]
    public async Task Queued_promotion_is_one_SQLite_write_and_failed_steering_keeps_the_original_queue_row()
    {
        var database = await DatabaseAsync();
        var actual = new TaskExecutionRepository(database);
        var controlled = new RefuseSteeredWrite(actual);
        var coordinator = new TaskExecutionCoordinator(controlled, new Sink());
        var task = await coordinator.BeginAsync(Guid.NewGuid(), Guid.NewGuid(), "queued compatibility work",
            TaskExecutionDurability.PersistedPlan, [], CancellationToken.None);
        var instruction = "Review the copper doorway.\n" + new string('m', 1600) + "\nKeep the final queue instruction.";
        var queued = await coordinator.SubmitFollowUpAsync(task.TaskId, instruction, TaskFollowUpMode.Queue,
            null, null, CancellationToken.None);
        var before = await PhysicalPayloadAsync(database, task.TaskId);
        controlled.Refuse = true;
        await Assert.ThrowsAsync<IOException>(() => coordinator.PromoteQueuedToSteerAsync(task.TaskId,
            queued.QueuedTask!.TaskId, null, CancellationToken.None));
        Assert.Equal(before, await PhysicalPayloadAsync(database, task.TaskId));
        controlled.Refuse = false;
        var promoted = await coordinator.PromoteQueuedToSteerAsync(task.TaskId, queued.QueuedTask!.TaskId, null, CancellationToken.None);
        Assert.Equal(queued.Snapshot.PersistenceRevision + 1, promoted.Snapshot.PersistenceRevision);
        Assert.Equal(QueuedFollowUpState.PromotedToSteer, Assert.Single(promoted.Snapshot.Queue).State);
        Assert.Equal(SteerInstructionState.Received, Assert.Single(promoted.Snapshot.Steers).State);
        Assert.Equal(instruction, Assert.Single(promoted.Snapshot.Steers).Instruction);
        Assert.Null(Assert.Single(promoted.Snapshot.Steers).Application);
    }

    [Fact]
    public async Task Temporary_queue_edit_and_promotion_preserve_existing_rows_without_saving_new_short_input()
    {
        var database = await DatabaseAsync();
        var repository = new TaskExecutionRepository(database);
        var original = Snapshot() with { Durability = TaskExecutionDurability.InMemoryContinuation };
        await repository.UpsertAsync(original, CancellationToken.None);
        var coordinator = new TaskExecutionCoordinator(repository, new Sink());
        var before = await PhysicalPayloadAsync(database, original.TaskId);
        const string input = "Put the silver bird beside the orange gate.";
        await Assert.ThrowsAsync<InvalidOperationException>(() => coordinator.SubmitFollowUpAsync(original.TaskId, input,
            TaskFollowUpMode.Queue, null, null, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => coordinator.EditQueuedAsync(original.TaskId,
            original.Queue[0].TaskId, input, null, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => coordinator.PromoteQueuedToSteerAsync(original.TaskId,
            original.Queue[0].TaskId, null, CancellationToken.None));
        Assert.Equal(before, await PhysicalPayloadAsync(database, original.TaskId));
        Assert.DoesNotContain(input, await PhysicalPayloadAsync(database, original.TaskId), StringComparison.Ordinal);
        var retained = (await repository.GetAsync(original.TaskId, CancellationToken.None))!;
        Assert.Equal(QueuedFollowUpState.Queued, Assert.Single(retained.Queue).State);
        Assert.Empty(retained.Steers);
    }

    private sealed class RefuseSteeredWrite(ITaskExecutionRepository original) : ITaskExecutionRepository
    {
        internal bool Refuse;
        public Task UpsertAsync(TaskExecutionSnapshot snapshot, CancellationToken token) => Refuse && snapshot.Steers.Count != 0
            ? Task.FromException(new IOException("Controlled original steering write refusal")) : original.UpsertAsync(snapshot, token);
        public Task<TaskExecutionSnapshot?> GetAsync(Guid taskId, CancellationToken token) => original.GetAsync(taskId, token);
        public Task<TaskExecutionSnapshot?> GetByContextAsync(Guid contextId, CancellationToken token) => original.GetByContextAsync(contextId, token);
        public Task<IReadOnlyList<TaskExecutionSnapshot>> GetResumableAsync(CancellationToken token) => original.GetResumableAsync(token);
    }

    [Fact]
    public async Task Legacy_steering_payload_keeps_numeric_state_and_never_invents_full_instruction_or_application()
    {
        var database = await DatabaseAsync();
        var repository = new TaskExecutionRepository(database);
        var task = Snapshot();
        var legacy = new SteerInstruction(Guid.NewGuid(), task.TaskId, task.ExecutionId, 1, "old truncated display summary",
            TaskFollowUpInference.Explicit, SteerInstructionState.Applied, [], task.CreatedAt);
        await repository.UpsertAsync(task with { Steers = [legacy] }, CancellationToken.None);
        using var payload = JsonDocument.Parse(await PhysicalPayloadAsync(database, task.TaskId));
        var stored = Assert.Single(payload.RootElement.GetProperty("steers").EnumerateArray());
        Assert.False(stored.TryGetProperty("instruction", out _));
        Assert.False(stored.TryGetProperty("originalInputOnly", out _));
        Assert.False(stored.TryGetProperty("contextId", out _));
        Assert.False(stored.TryGetProperty("receivedRevision", out _));
        Assert.False(stored.TryGetProperty("application", out _));
        Assert.Equal(2, stored.GetProperty("state").GetInt32());
        var restored = Assert.IsType<TaskExecutionSnapshot>(await repository.GetAsync(task.TaskId, CancellationToken.None));
        var observed = Assert.Single(restored.Steers);
        Assert.Equal(legacy.Summary, observed.Summary);
        Assert.Equal(SteerInstructionState.Applied, observed.State);
        Assert.Null(observed.Instruction);
        Assert.Null(observed.OriginalInputOnly);
        Assert.Null(observed.ContextId);
        Assert.Null(observed.ReceivedRevision);
        Assert.Null(observed.Application);
    }

    [Fact]
    public async Task Task_census_pages_all_canonical_keys_including_older_completed_and_shared_context_tasks_without_duplicates()
    {
        var database = await DatabaseAsync();
        var repository = new TaskExecutionRepository(database);
        var ids = Enumerable.Range(1, 6).Select(number => Guid.Parse($"00000000-0000-0000-0000-{number:000000000000}")).ToArray();
        var context = Guid.NewGuid();
        var rows = new List<TaskExecutionSnapshot>();
        foreach (var (id, index) in ids.Select((id, index) => (id, index)).Reverse())
        {
            var row = Snapshot() with
            {
                TaskId = id, ContextId = context, Queue = [], Plan = [], LastCheckpointActionId = null,
                State = index % 2 == 0 ? TaskExecutionLifecycle.Completed : TaskExecutionLifecycle.Cancelled,
                CreatedAt = DateTimeOffset.UnixEpoch.AddDays(-30 + index), UpdatedAt = DateTimeOffset.UnixEpoch.AddDays(-index)
            };
            rows.Add(row); await repository.UpsertAsync(row, CancellationToken.None);
        }
        var first = await repository.ReadTaskCandidatesAsync(2, null, CancellationToken.None);
        Assert.Equal(ids[..2], first.TaskIds);
        Assert.Equal(ids[1], first.NextTaskId);
        // A real activity timestamp change must not shift the already issued key cursor.
        var changed = rows.Single(row => row.TaskId == ids[0]) with { UpdatedAt = DateTimeOffset.UtcNow, PersistenceRevision = 2 };
        await repository.UpsertAsync(changed, CancellationToken.None);
        var second = await repository.ReadTaskCandidatesAsync(2, first.NextTaskId, CancellationToken.None);
        var third = await repository.ReadTaskCandidatesAsync(2, second.NextTaskId, CancellationToken.None);
        Assert.Equal(ids, first.TaskIds.Concat(second.TaskIds).Concat(third.TaskIds));
        Assert.Null(third.NextTaskId);
        Assert.All(first.TaskIds.Concat(second.TaskIds).Concat(third.TaskIds).GroupBy(id => id), group => Assert.Single(group));
        Assert.Equal(context, (await repository.GetAsync(ids[5], CancellationToken.None))!.ContextId);
        Assert.Equal(1, (await repository.GetAsync(ids[5], CancellationToken.None))!.PersistenceRevision);
    }

    [Fact]
    public async Task Task_census_is_bounded_and_refuses_invalid_cursors_without_creating_rows()
    {
        var repository = new TaskExecutionRepository(await DatabaseAsync());
        Assert.Empty((await repository.ReadTaskCandidatesAsync(10, null, CancellationToken.None)).TaskIds);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => repository.ReadTaskCandidatesAsync(0, null, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => repository.ReadTaskCandidatesAsync(101, null, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => repository.ReadTaskCandidatesAsync(10, Guid.Empty, CancellationToken.None));
        Assert.Empty((await repository.ReadTaskCandidatesAsync(10, null, CancellationToken.None)).TaskIds);
    }

    [Fact]
    public async Task A_stale_checkpoint_preserves_the_current_accepted_plan_and_queue()
    {
        var database = await DatabaseAsync();
        var first = Snapshot();
        var owner = new TaskExecutionRepository(database);
        await owner.UpsertAsync(first, CancellationToken.None);
        var original = Assert.IsType<TaskExecutionSnapshot>(await owner.GetAsync(first.TaskId, CancellationToken.None));
        var winner = original with { PromptSummary = "Accepted checkpoint", PersistenceRevision = 2 };
        await owner.UpsertAsync(winner, CancellationToken.None);
        var committed = await PhysicalPayloadAsync(database, first.TaskId);
        var stale = original with
        {
            PromptSummary = "Stale work",
            PersistenceRevision = 2,
            Plan = [original.Plan[0] with { State = TaskPlanNodeState.Failed }],
            Queue = [],
            LastCheckpointActionId = null
        };

        var conflict = await Assert.ThrowsAsync<TaskExecutionRevisionConflictException>(() =>
            new TaskExecutionRepository(new SqliteDatabase(paths)).UpsertAsync(stale, CancellationToken.None));

        Assert.Equal(first.TaskId, conflict.TaskId);
        Assert.Equal(1, conflict.ExpectedRevision);
        Assert.Equal(2, conflict.ProposedRevision);
        Assert.Equal(committed, await PhysicalPayloadAsync(database, first.TaskId));
        var current = Assert.IsType<TaskExecutionSnapshot>(await owner.GetAsync(first.TaskId, CancellationToken.None));
        Assert.Equal(winner.ExecutionId, current.ExecutionId);
        Assert.Equal(2, current.PersistenceRevision);
        Assert.Equal(TaskPlanNodeState.Completed, Assert.Single(current.Plan).State);
        Assert.Equal(winner.LastCheckpointActionId, current.LastCheckpointActionId);
        Assert.Equal(first.Queue[0].TaskId, Assert.Single(current.Queue).TaskId);
    }

    [Fact]
    public async Task Two_independent_connections_commit_exactly_one_competing_checkpoint()
    {
        var database = await DatabaseAsync();
        var original = Snapshot();
        await new TaskExecutionRepository(database).UpsertAsync(original, CancellationToken.None);
        var left = original with { PromptSummary = "Left", PersistenceRevision = 2 };
        var right = original with { PromptSummary = "Right", PersistenceRevision = 2 };
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<bool> SaveAsync(TaskExecutionSnapshot candidate)
        {
            await start.Task;
            try
            {
                await new TaskExecutionRepository(new SqliteDatabase(paths)).UpsertAsync(candidate, CancellationToken.None);
                return true;
            }
            catch (TaskExecutionRevisionConflictException) { return false; }
        }
        var a = SaveAsync(left);
        var b = SaveAsync(right);
        start.SetResult();
        var results = await Task.WhenAll(a, b);

        Assert.Single(results, result => result);
        Assert.Single(results, result => !result);
        var current = Assert.IsType<TaskExecutionSnapshot>(await new TaskExecutionRepository(database).GetAsync(original.TaskId, CancellationToken.None));
        Assert.Equal(results[0] ? "Left" : "Right", current.PromptSummary);
        Assert.Equal(2, current.PersistenceRevision);
        Assert.Equal(original.ExecutionId, current.ExecutionId);
        Assert.Equal(TaskPlanNodeState.Completed, Assert.Single(current.Plan).State);
        Assert.Equal(original.LastCheckpointActionId, current.LastCheckpointActionId);
    }

    [Fact]
    public async Task A_missing_task_cannot_be_recreated_by_a_stale_continuation()
    {
        var database = await DatabaseAsync();
        var candidate = Snapshot() with { PersistenceRevision = 2 };
        var repository = new TaskExecutionRepository(database);

        await Assert.ThrowsAsync<TaskExecutionRevisionConflictException>(() => repository.UpsertAsync(candidate, CancellationToken.None));
        Assert.Null(await repository.GetAsync(candidate.TaskId, CancellationToken.None));
    }

    [Fact]
    public async Task A_checkpoint_cannot_change_the_existing_execution_identity()
    {
        var database = await DatabaseAsync();
        var original = Snapshot();
        var repository = new TaskExecutionRepository(database);
        await repository.UpsertAsync(original, CancellationToken.None);
        var candidate = original with { ExecutionId = Guid.NewGuid(), PersistenceRevision = 2 };

        await Assert.ThrowsAsync<TaskExecutionRevisionConflictException>(() => repository.UpsertAsync(candidate, CancellationToken.None));
        var current = Assert.IsType<TaskExecutionSnapshot>(await repository.GetAsync(original.TaskId, CancellationToken.None));
        Assert.Equal(original.ExecutionId, current.ExecutionId);
        Assert.Equal(1, current.PersistenceRevision);
    }

    [Fact]
    public async Task Legacy_payloads_receive_zero_revision_then_commit_the_first_versioned_checkpoint()
    {
        var database = await DatabaseAsync();
        var original = Snapshot() with { PersistenceRevision = 0 };
        var legacy = JsonSerializer.SerializeToNode(original, new JsonSerializerOptions(JsonSerializerDefaults.Web))!.AsObject();
        Assert.True(legacy.Remove("persistenceRevision"));
        await using (var connection = await database.OpenAsync(CancellationToken.None))
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                INSERT INTO task_execution_state(task_id,context_id,execution_id,state,durability,plan_version,payload_json,created_at,updated_at)
                VALUES($task,$context,$execution,$state,$durability,$plan,$payload,$created,$updated);
                """;
            command.Parameters.AddWithValue("$task", original.TaskId.ToString());
            command.Parameters.AddWithValue("$context", original.ContextId.ToString());
            command.Parameters.AddWithValue("$execution", original.ExecutionId.ToString());
            command.Parameters.AddWithValue("$state", (int)original.State);
            command.Parameters.AddWithValue("$durability", (int)original.Durability);
            command.Parameters.AddWithValue("$plan", original.PlanVersion);
            command.Parameters.AddWithValue("$payload", legacy.ToJsonString());
            command.Parameters.AddWithValue("$created", original.CreatedAt.ToString("O"));
            command.Parameters.AddWithValue("$updated", original.UpdatedAt.ToString("O"));
            Assert.Equal(1, await command.ExecuteNonQueryAsync());
        }
        var repository = new TaskExecutionRepository(database);
        var loaded = Assert.IsType<TaskExecutionSnapshot>(await repository.GetByContextAsync(original.ContextId, CancellationToken.None));
        Assert.Equal(0, loaded.PersistenceRevision);
        await repository.UpsertAsync(loaded with { PersistenceRevision = 1 }, CancellationToken.None);

        var resumable = Assert.Single(await repository.GetResumableAsync(CancellationToken.None));
        Assert.Equal(1, resumable.PersistenceRevision);
        Assert.Equal(original.TaskId, resumable.TaskId);
        Assert.Equal(TaskPlanNodeState.Completed, Assert.Single(resumable.Plan).State);
    }

    [Fact]
    public async Task A_payload_revision_mismatch_is_refused_by_every_read_path()
    {
        var database = await DatabaseAsync();
        var original = Snapshot();
        var repository = new TaskExecutionRepository(database);
        await repository.UpsertAsync(original, CancellationToken.None);
        await using (var connection = await database.OpenAsync(CancellationToken.None))
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "UPDATE task_execution_state SET persistence_revision=2 WHERE task_id=$task;";
            command.Parameters.AddWithValue("$task", original.TaskId.ToString());
            Assert.Equal(1, await command.ExecuteNonQueryAsync());
        }

        await Assert.ThrowsAsync<InvalidDataException>(() => repository.GetAsync(original.TaskId, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidDataException>(() => repository.GetByContextAsync(original.ContextId, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidDataException>(() => repository.GetResumableAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Invalid_revision_and_cancelled_admission_write_no_checkpoint()
    {
        var database = await DatabaseAsync();
        var original = Snapshot();
        var repository = new TaskExecutionRepository(database);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => repository.UpsertAsync(original with { PersistenceRevision = 0 }, CancellationToken.None));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => repository.UpsertAsync(original, cancellation.Token));
        Assert.Null(await repository.GetAsync(original.TaskId, CancellationToken.None));
    }

    [Fact]
    public async Task Cancelled_original_checkpoint_observation_preserves_SQLite_task_for_same_checkpoint_retry()
    {
        var database = await DatabaseAsync();
        var repository = new TaskExecutionRepository(database);
        var original = Snapshot();
        await repository.UpsertAsync(original, CancellationToken.None);
        var checkpoints = new CheckpointProbe(new CheckpointInfo(Guid.NewGuid(), original.ContextId, null,
            "synthetic-workspace", "same original", CheckpointMode.BeforeFileChanges, 0, DateTimeOffset.UtcNow),
            original.ExecutionId);
        var coordinator = new TaskExecutionCoordinator(repository, new Sink(),
            checkpointRepository: checkpoints, checkpointObservationSource: checkpoints);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        checkpoints.BeforeRead = async token =>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(token).ConfigureAwait(false);
        };
        using var cancellation = new CancellationTokenSource();
        var cancelled = coordinator.RecordCheckpointAsync(original.TaskId, original.ExecutionId,
            checkpoints.Record.Id, cancellation.Token);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        }
        finally
        {
            cancellation.Cancel();
            release.TrySetResult();
            _ = await Record.ExceptionAsync(() => cancelled);
        }

        var unchanged = Assert.IsType<TaskExecutionSnapshot>(await repository.GetAsync(original.TaskId, CancellationToken.None));
        Assert.Equal(original.PersistenceRevision, unchanged.PersistenceRevision);
        Assert.Null(unchanged.CheckpointId);
        Assert.Equal(original.ExecutionId, unchanged.ExecutionId);
        Assert.Equal(original.Plan.Select(action => action.ActionId), unchanged.Plan.Select(action => action.ActionId));
        Assert.Equal(original.Queue.Select(task => task.TaskId), unchanged.Queue.Select(task => task.TaskId));

        checkpoints.BeforeRead = null;
        var retried = await coordinator.RecordCheckpointAsync(original.TaskId, original.ExecutionId,
            checkpoints.Record.Id, CancellationToken.None);
        Assert.Equal(checkpoints.Record.Id, retried.CheckpointId);
        Assert.Equal(original.PersistenceRevision + 1, retried.PersistenceRevision);
        var persisted = Assert.IsType<TaskExecutionSnapshot>(await repository.GetAsync(original.TaskId, CancellationToken.None));
        Assert.Equal(checkpoints.Record.Id, persisted.CheckpointId);
        Assert.Equal(retried.PersistenceRevision, persisted.PersistenceRevision);
        Assert.Equal(original.Plan.Select(action => action.ActionId), persisted.Plan.Select(action => action.ActionId));
        Assert.Equal(original.Queue.Select(task => task.TaskId), persisted.Queue.Select(task => task.TaskId));
    }

    [Fact]
    public async Task Late_cancelled_checkpoint_callbacks_cannot_commit_SQLite_task_revision()
    {
        var database = await DatabaseAsync();
        var repository = new TaskExecutionRepository(database);
        var original = Snapshot();
        await repository.UpsertAsync(original, CancellationToken.None);
        var checkpoints = new CheckpointProbe(new CheckpointInfo(Guid.NewGuid(), original.ContextId, null,
            "synthetic-workspace", "late same original", CheckpointMode.BeforeFileChanges, 0, DateTimeOffset.UtcNow),
            original.ExecutionId);
        var coordinator = new TaskExecutionCoordinator(repository, new Sink(),
            checkpointRepository: checkpoints, checkpointObservationSource: checkpoints);
        var observationEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseObservation = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lookupEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseLookup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        checkpoints.BeforeRead = async _ =>
        {
            observationEntered.TrySetResult();
            await releaseObservation.Task.ConfigureAwait(false);
        };
        checkpoints.BeforeCheckpointRead = async () =>
        {
            lookupEntered.TrySetResult();
            await releaseLookup.Task.ConfigureAwait(false);
        };
        checkpoints.IgnoreGetCancellation = true;
        using var cancellation = new CancellationTokenSource();
        var lateWrite = coordinator.RecordCheckpointAsync(original.TaskId, original.ExecutionId,
            checkpoints.Record.Id, cancellation.Token);
        try
        {
            await observationEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            cancellation.Cancel();
            Assert.False(lateWrite.IsCompleted);
            releaseObservation.TrySetResult();
            await lookupEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            releaseLookup.TrySetResult();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => lateWrite);
        }
        finally
        {
            cancellation.Cancel();
            releaseObservation.TrySetResult();
            releaseLookup.TrySetResult();
            _ = await Record.ExceptionAsync(() => lateWrite);
        }

        var unchanged = Assert.IsType<TaskExecutionSnapshot>(await repository.GetAsync(original.TaskId, CancellationToken.None));
        Assert.Equal(original.PersistenceRevision, unchanged.PersistenceRevision);
        Assert.Null(unchanged.CheckpointId);
        Assert.Equal(original.ExecutionId, unchanged.ExecutionId);
        Assert.Equal(original.Plan.Select(action => action.ActionId), unchanged.Plan.Select(action => action.ActionId));
        Assert.Equal(original.Queue.Select(task => task.TaskId), unchanged.Queue.Select(task => task.TaskId));

        checkpoints.BeforeRead = null;
        checkpoints.BeforeCheckpointRead = null;
        checkpoints.IgnoreGetCancellation = false;
        var retried = await coordinator.RecordCheckpointAsync(original.TaskId, original.ExecutionId,
            checkpoints.Record.Id, CancellationToken.None);
        Assert.Equal(checkpoints.Record.Id, retried.CheckpointId);
        Assert.Equal(original.PersistenceRevision + 1, retried.PersistenceRevision);
        var persisted = Assert.IsType<TaskExecutionSnapshot>(await repository.GetAsync(original.TaskId, CancellationToken.None));
        Assert.Equal(checkpoints.Record.Id, persisted.CheckpointId);
        Assert.Equal(retried.PersistenceRevision, persisted.PersistenceRevision);
        Assert.Equal(original.Plan.Select(action => action.ActionId), persisted.Plan.Select(action => action.ActionId));
        Assert.Equal(original.Queue.Select(task => task.TaskId), persisted.Queue.Select(task => task.TaskId));
    }

    [Theory]
    [InlineData("task")]
    [InlineData("context")]
    [InlineData("execution")]
    public async Task A_payload_identity_mismatch_is_refused_by_every_read_path(string changedIdentity)
    {
        var database = await DatabaseAsync();
        var original = Snapshot();
        var repository = new TaskExecutionRepository(database);
        await repository.UpsertAsync(original, CancellationToken.None);
        var corrupt = changedIdentity switch
        {
            "task" => original with { TaskId = Guid.NewGuid() },
            "context" => original with { ContextId = Guid.NewGuid() },
            "execution" => original with { ExecutionId = Guid.NewGuid() },
            _ => throw new ArgumentOutOfRangeException(nameof(changedIdentity))
        };
        await using (var connection = await database.OpenAsync(CancellationToken.None))
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "UPDATE task_execution_state SET payload_json=$payload WHERE task_id=$task;";
            command.Parameters.AddWithValue("$task", original.TaskId.ToString());
            command.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(corrupt, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            Assert.Equal(1, await command.ExecuteNonQueryAsync());
        }

        await Assert.ThrowsAsync<InvalidDataException>(() => repository.GetAsync(original.TaskId, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidDataException>(() => repository.GetByContextAsync(original.ContextId, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidDataException>(() => repository.GetResumableAsync(CancellationToken.None));
    }

    private async Task<SqliteDatabase> DatabaseAsync()
    {
        var database = new SqliteDatabase(paths);
        await database.InitializeAsync(CancellationToken.None);
        return database;
    }

    private static async Task<string> PhysicalPayloadAsync(SqliteDatabase database, Guid taskId)
    {
        await using var connection = await database.OpenAsync(CancellationToken.None);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT payload_json FROM task_execution_state WHERE task_id=$task;";
        command.Parameters.AddWithValue("$task", taskId.ToString());
        return Assert.IsType<string>(await command.ExecuteScalarAsync());
    }

    private static TaskExecutionSnapshot Snapshot()
    {
        var now = DateTimeOffset.UtcNow;
        var taskId = Guid.NewGuid();
        var executionId = Guid.NewGuid();
        var completed = new TaskPlanNode(Guid.NewGuid(), null, "Accepted action", TaskPlanNodeState.Completed, TaskActionInterruptionPolicy.AtomicCommit, 1);
        return new(taskId, Guid.NewGuid(), executionId, "Task", TaskExecutionLifecycle.Running,
            TaskExecutionDurability.RecoverableCheckpoint, 1, [completed], [],
            [new(Guid.NewGuid(), taskId, executionId, "Queued follow-up", 1, 0, QueuedFollowUpState.Queued, null, now, now)],
            [], completed.ActionId, now, now) { PersistenceRevision = 1 };
    }

    public void Dispose() => paths.Dispose();

    private sealed class Sink : IExecutionEventSink
    {
        public bool TryPublish(ExecutionEvent executionEvent) => true;
    }

    private sealed class CheckpointProbe(CheckpointInfo record, Guid executionId)
        : ICheckpointRepository, ICheckpointExecutionObservationSource
    {
        public CheckpointInfo Record { get; } = record;
        public Func<CancellationToken, Task>? BeforeRead { get; set; }
        public Func<Task>? BeforeCheckpointRead { get; set; }
        public bool IgnoreGetCancellation { get; set; }

        public async Task<CheckpointInfo?> GetOriginalCheckpointAsync(Guid actualExecutionId, Guid checkpointId,
            CancellationToken cancellationToken)
        {
            if (BeforeRead is { } before) await before(cancellationToken).ConfigureAwait(false);
            return actualExecutionId == executionId && checkpointId == Record.Id ? Record : null;
        }

        public async Task<CheckpointInfo?> GetAsync(Guid checkpointId, CancellationToken cancellationToken)
        {
            if (BeforeCheckpointRead is { } before) await before().ConfigureAwait(false);
            if (!IgnoreGetCancellation) cancellationToken.ThrowIfCancellationRequested();
            return checkpointId == Record.Id ? Record : null;
        }

        public Task SaveAsync(CheckpointInfo checkpoint, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<CheckpointInfo?> GetLatestAsync(Guid? conversationId, string workspaceRoot, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<long> GetLatestVersionSequenceAsync(string workspaceRoot, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<WorkspaceRestoreEntry>> GetVersionsSinceAsync(string workspaceRoot, long sequence, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<WorkspaceRestoreEntry?> GetLatestVersionAsync(string workspaceRoot, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class TestPaths : IAppPaths, IDisposable
    {
        public string DataDirectory { get; } = Path.Combine(Path.GetTempPath(), "haven-task-cas-" + Guid.NewGuid().ToString("N"));
        public string DatabasePath => Path.Combine(DataDirectory, "tasks.db");
        public string BrowserProfileDirectory => Path.Combine(DataDirectory, "browser");
        public string AttachmentsDirectory => Path.Combine(DataDirectory, "attachments");
        public string LogsDirectory => Path.Combine(DataDirectory, "logs");
        public string LegacyStatePath => Path.Combine(DataDirectory, "missing.json");
        public TestPaths() => Directory.CreateDirectory(DataDirectory);
        public void Dispose()
        {
            try { Directory.Delete(DataDirectory, true); }
            catch (IOException) { }
        }
    }
}
