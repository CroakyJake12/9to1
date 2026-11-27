using System.Text.Json;
using Haven.Application;
using Haven.Core;
using Haven.Infrastructure;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Haven.Desktop.Tests;

public sealed partial class ChatCanonicalContextProducerTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Held_original_stream_receives_exact_full_steer_only_in_next_request_and_never_in_a_later_turn(bool temporary, bool shortInput)
    {
        var paths = new SteeringSqlitePaths();
        Directory.CreateDirectory(paths.DataDirectory); _ownedWorkspaces.Add(paths.DataDirectory);
        var database = new SqliteDatabase(paths);
        await database.InitializeAsync(TestContext.Current.CancellationToken);
        var emittedEvents = new Sink();
        var h = Harness.Create(temporary, actualTaskRepository: new TaskExecutionRepository(database), actualEvents: emittedEvents);
        h.Provider.BindResponse = true; h.Provider.MultipleSteeringResponses = true;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var streamEnds = 0;
        var statusObservations = new List<TaskExecutionSnapshot>();
        h.Coordinator.SnapshotChanged += (_, status) => statusObservations.Add(status);
        h.Provider.OnStreamFinally = async () =>
        {
            if (Interlocked.Increment(ref streamEnds) == 1) { entered.TrySetResult(); await release.Task; }
        };
        const string initialInput = "Please examine the amber compass beside the painted orchard.";
        var instruction = shortInput ? "Please keep the cedar window beside the striped lantern."
            : "  actually retain password=fictional-steering-input\n" + new string('x', 900) + "\nUse the final exact instruction.  ";
        var privateMarker = shortInput ? instruction : "fictional-steering-input";
        await WithResponseOwnersAsync(h, [], async () =>
        {
            var run = h.RunAsync(initialInput);
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
                var first = Assert.Single(h.Capture.Chat).Request;
                var frozen = JsonSerializer.Serialize(first);
                var task = h.Service.CurrentCanonicalTask!;
                var received = await h.Coordinator.SubmitFollowUpAsync(task.TaskId, instruction,
                    TaskFollowUpMode.Steer, null, null, TestContext.Current.CancellationToken);
                var steer = Assert.IsType<SteerInstruction>(received.Steer);
                Assert.Equal(temporary ? null : instruction, steer.Instruction);
                Assert.Equal(temporary ? true : (bool?)null, steer.OriginalInputOnly);
                if (temporary) await AssertNoTemporarySteerPersistenceAsync(database, paths, task.TaskId, privateMarker, initialInput);
                Assert.DoesNotContain(privateMarker, steer.Summary, StringComparison.Ordinal);
                if (temporary)
                {
                    Assert.Equal("Temporary task", received.Snapshot.PromptSummary);
                    Assert.Equal("Temporary steering instruction", steer.Summary);
                    const string queueMarker = "Please place the violet ruler near the stone arch.";
                    var rejectedQueue = h.Coordinator.SubmitFollowUpAsync(task.TaskId, queueMarker, TaskFollowUpMode.Queue, null, null,
                        TestContext.Current.CancellationToken);
                    var queueRefusal = await Assert.ThrowsAsync<InvalidOperationException>(() => rejectedQueue);
                    Assert.Contains("Save the conversation explicitly", queueRefusal.Message, StringComparison.Ordinal);
                    Assert.True(h.Coordinator.IsAcknowledgedOriginalFollowUpInputRefusal(rejectedQueue));
                    Assert.False(h.Coordinator.IsAcknowledgedOriginalFollowUpInputRefusal(Task.FromException<FollowUpDecision>(queueRefusal)));
                    Assert.Equal(received.Snapshot.PersistenceRevision,
                        (await h.Coordinator.GetAsync(task.TaskId, TestContext.Current.CancellationToken))!.PersistenceRevision);
                    await AssertNoTemporarySteerPersistenceAsync(database, paths, task.TaskId, privateMarker, initialInput, queueMarker);
                    Assert.DoesNotContain(privateMarker, JsonSerializer.Serialize(emittedEvents.Values), StringComparison.Ordinal);
                    Assert.DoesNotContain(initialInput, JsonSerializer.Serialize(emittedEvents.Values), StringComparison.Ordinal);
                }
                Assert.Equal(SteerInstructionState.Received, steer.State);
                Assert.Null(steer.Application);
                Assert.Equal(task.ContextId, steer.ContextId);
                Assert.Equal(received.Snapshot.PersistenceRevision, steer.ReceivedRevision);
                Assert.Equal(TaskPlanNodeState.Running, Assert.Single(received.Snapshot.Plan,
                    node => node.ActionId == first.ExecutionContext!.ActionId).State);
                Assert.DoesNotContain(first.Messages, message => message.Content == instruction);
                Assert.False(run.IsCompleted);
                release.TrySetResult();
                await run.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
                Assert.Equal(frozen, JsonSerializer.Serialize(first));
                Assert.Equal(2, h.Capture.Chat.Count);
                var next = h.Capture.Chat[1];
                Assert.Equal(SteerInstructionState.Received, Assert.Single(next.Current.Steers).State);
                Assert.Single(next.Request.Messages, message => message.Role == "user" && message.Content == instruction);
                Assert.Equal(task.TaskId, next.Request.ExecutionContext!.TaskId);
                Assert.Equal(task.ExecutionId, next.Request.ExecutionContext.ExecutionId);
                Assert.NotEqual(first.ExecutionContext!.ActionId, next.Request.ExecutionContext.ActionId);
                var finished = h.Service.CurrentCanonicalTask!;
                var applied = Assert.Single(finished.Steers);
                Assert.Equal(SteerInstructionState.Applied, applied.State);
                Assert.Equal(next.Request.ExecutionContext.ActionId, applied.Application!.ResponseActionId);
                Assert.Equal(h.Provider.ResponseAck!.ActualActionId, applied.Application.ResponseActionId);
                Assert.Equal(h.Provider.ResponseAdmission!.AttemptId, applied.Application.AttemptId);
                Assert.Equal(TaskExecutionLifecycle.Completed, finished.State);
                Assert.Null(applied.Instruction);
                Assert.All(statusObservations.SelectMany(status => status.Steers), steer => Assert.Null(steer.Instruction));
                Assert.DoesNotContain(privateMarker, JsonSerializer.Serialize(statusObservations), StringComparison.Ordinal);
                if (temporary)
                {
                    Assert.DoesNotContain(initialInput, JsonSerializer.Serialize(statusObservations), StringComparison.Ordinal);
                    Assert.DoesNotContain(privateMarker, JsonSerializer.Serialize(emittedEvents.Values), StringComparison.Ordinal);
                    Assert.DoesNotContain(initialInput, JsonSerializer.Serialize(emittedEvents.Values), StringComparison.Ordinal);
                }
                Assert.Equal(TaskPlanNodeState.Completed, Assert.Single(finished.Plan,
                    node => node.ActionId == first.ExecutionContext.ActionId).State);
                Assert.Equal(2, h.Provider.Frames);
                Assert.Equal(0, h.Workspace.Effects);

                await h.RunAsync("new unrelated turn");
                var later = h.Capture.Chat[2].Request;
                Assert.NotEqual(task.TaskId, later.ExecutionContext!.TaskId);
                Assert.NotEqual(task.ExecutionId, later.ExecutionContext.ExecutionId);
                Assert.DoesNotContain(later.Messages, message => message.Content == instruction);
                Assert.Empty(h.Service.CurrentCanonicalTask!.Steers);
                var original = (await h.Coordinator.GetAsync(task.TaskId, TestContext.Current.CancellationToken))!;
                Assert.Equal(applied.Application, Assert.Single(original.Steers).Application);
                Assert.Equal(temporary ? null : instruction, Assert.Single(original.Steers).Instruction);
                if (temporary) await AssertNoTemporarySteerPersistenceAsync(database, paths, task.TaskId, privateMarker, initialInput);
                Assert.Null(h.Coordinator.TryGetOriginalResponseActionSource(next.Request with { }));
                await using var ownedConnection = await database.OpenAsync(TestContext.Current.CancellationToken);
                SqliteConnection.ClearPool(ownedConnection);
            }
            finally
            {
                release.TrySetResult();
                await JoinIndependentFixtureCleanupAsync(run, TimeSpan.FromSeconds(5));
            }
        });
    }

    [Fact]
    public async Task Held_tool_responses_do_not_execute_old_proposals_and_keep_exact_steering_through_later_same_run_requests()
    {
        var h = Harness.Create(temporary: true, tools: true);
        h.Provider.BindResponse = true; h.Provider.MultipleSteeringResponses = true;
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstResponse = new TaskCompletionSource<OllamaToolResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondResponse = new TaskCompletionSource<OllamaToolResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Provider.ControlledResponse = firstResponse.Task;
        h.Provider.OnToolFrameEntered = count =>
        { if (count == 1) firstEntered.TrySetResult(); else if (count == 2) secondEntered.TrySetResult(); };
        const string firstInstruction = "Use the corrected destination and do not execute the old file proposal.";
        const string secondInstruction = "Keep that destination; include the final extra requirement.";
        OllamaToolResponse OldProposal(string name)
        {
            using var arguments = JsonDocument.Parse("{\"path\":\"stale.txt\",\"content\":\"must not be written\"}");
            return new OllamaToolResponse(name, [new OllamaToolCall("write_file", arguments.RootElement.EnumerateObject()
                .ToDictionary(value => value.Name, value => value.Value.Clone()))])
            { EffectiveModel = new ProviderModelDescriptor("ollama", true, h.Model) };
        }
        await WithResponseOwnersAsync(h, [], async () =>
        {
            var run = h.RunAsync("original tool work", explicitCapabilities: [ToolCapability.Tools]);
            try
            {
                var reached = await Task.WhenAny(firstEntered.Task, run).WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
                if (ReferenceEquals(reached, run)) await run;
                await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
                var first = Assert.Single(h.Capture.Tools).Request;
                var frozen = JsonSerializer.Serialize(first);
                var task = h.Service.CurrentCanonicalTask!;
                var receivedFirst = await h.Coordinator.SubmitFollowUpAsync(task.TaskId, firstInstruction,
                    TaskFollowUpMode.Steer, null, null, TestContext.Current.CancellationToken);
                Assert.Equal(SteerInstructionState.Received, receivedFirst.Steer!.State);
                Assert.Null(receivedFirst.Steer.Application);
                h.Provider.ControlledResponse = secondResponse.Task;
                firstResponse.TrySetResult(OldProposal("First stale proposal"));
                await secondEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
                var second = h.Capture.Tools[1].Request;
                Assert.Single(second.Messages, message => message.Role == "user" && message.Content == firstInstruction);
                Assert.Equal(task.TaskId, second.ExecutionContext!.TaskId);
                Assert.Equal(task.ExecutionId, second.ExecutionContext.ExecutionId);
                var firstApplied = Assert.Single((await h.Coordinator.GetAsync(task.TaskId, TestContext.Current.CancellationToken))!.Steers);
                Assert.Equal(SteerInstructionState.Applied, firstApplied.State);
                Assert.Equal(second.ExecutionContext.ActionId, firstApplied.Application!.ResponseActionId);
                Assert.Equal(0, h.ToolOwner.Preparations);
                Assert.Equal(0, h.Workspace.Effects);
                var receivedSecond = await h.Coordinator.SubmitFollowUpAsync(task.TaskId, secondInstruction,
                    TaskFollowUpMode.Steer, null, null, TestContext.Current.CancellationToken);
                Assert.Null(receivedSecond.Steer!.Application);
                h.Provider.ControlledResponse = Task.FromResult(new OllamaToolResponse("Corrected final response", []));
                secondResponse.TrySetResult(OldProposal("Second stale proposal"));
                await run.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
                Assert.Equal(3, h.Capture.Tools.Count);
                var third = h.Capture.Tools[2].Request;
                Assert.Single(third.Messages, message => message.Role == "user" && message.Content == firstInstruction);
                Assert.Single(third.Messages, message => message.Role == "user" && message.Content == secondInstruction);
                Assert.DoesNotContain(third.Messages, message => message.Role == "tool");
                Assert.Equal(task.TaskId, third.ExecutionContext!.TaskId);
                Assert.Equal(task.ExecutionId, third.ExecutionContext.ExecutionId);
                Assert.Equal(frozen, JsonSerializer.Serialize(first));
                var finished = (await h.Coordinator.GetAsync(task.TaskId, TestContext.Current.CancellationToken))!;
                Assert.Equal(TaskExecutionLifecycle.Completed, finished.State);
                Assert.All(finished.Steers, steer => Assert.Equal(SteerInstructionState.Applied, steer.State));
                Assert.Equal(second.ExecutionContext.ActionId, finished.Steers[0].Application!.ResponseActionId);
                Assert.Equal(third.ExecutionContext.ActionId, finished.Steers[1].Application!.ResponseActionId);
                Assert.All(finished.Plan, node => { Assert.Null(node.OriginalToolIntent); Assert.Null(node.Acceptance); });
                Assert.Equal(0, h.ToolOwner.Preparations);
                Assert.Equal(0, h.Workspace.Effects);
                await h.RunAsync("unrelated later tool turn", explicitCapabilities: [ToolCapability.Tools]);
                var later = h.Capture.Tools[3].Request;
                Assert.NotEqual(task.TaskId, later.ExecutionContext!.TaskId);
                Assert.DoesNotContain(later.Messages, message => message.Content == firstInstruction || message.Content == secondInstruction);
            }
            finally
            {
                firstResponse.TrySetResult(OldProposal("Released first proposal"));
                secondResponse.TrySetResult(OldProposal("Released second proposal"));
                await JoinIndependentFixtureCleanupAsync(run, TimeSpan.FromSeconds(5));
            }
        });
    }

    [Fact]
    public async Task Revision_change_after_steer_request_capture_refuses_registration_without_applied_state_or_second_dispatch()
    {
        var h = Harness.Create(temporary: true);
        h.Provider.BindResponse = true; h.Provider.MultipleSteeringResponses = true;
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var nextEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseNext = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ends = 0; var binds = 0;
        h.Provider.OnStreamFinally = async () =>
        { if (Interlocked.Increment(ref ends) == 1) { firstEntered.TrySetResult(); await releaseFirst.Task; } };
        h.Provider.BeforeResponseBind = async () =>
        { if (Interlocked.Increment(ref binds) == 2) { nextEntered.TrySetResult(); await releaseNext.Task; } };
        var known = new List<Exception>();
        await WithResponseOwnersAsync(h, known, async () =>
        {
            var run = h.RunAsync("original input");
            try
            {
                await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
                var task = h.Service.CurrentCanonicalTask!;
                var first = await h.Coordinator.SubmitFollowUpAsync(task.TaskId, "first full correction",
                    TaskFollowUpMode.Steer, null, null, TestContext.Current.CancellationToken);
                releaseFirst.TrySetResult();
                await nextEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
                var captured = h.Capture.Chat[1].Request;
                await h.Coordinator.SubmitFollowUpAsync(task.TaskId, "later source revision",
                    TaskFollowUpMode.Steer, null, null, TestContext.Current.CancellationToken);
                releaseNext.TrySetResult();
                var failure = await Record.ExceptionAsync(() => run.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
                Assert.NotNull(failure);
                Assert.Contains(OriginalCauses(failure!), cause => cause is InvalidOperationException
                    && cause.Message == "The actual Running ACK changed before response registration.");
                known.AddRange(OriginalCauses(failure!));
                var current = (await h.Coordinator.GetAsync(task.TaskId, TestContext.Current.CancellationToken))!;
                Assert.All(current.Steers, steer => Assert.Null(steer.Application));
                Assert.Equal(SteerInstructionState.Received, Assert.Single(current.Steers, steer => steer.Id == first.Steer!.Id).State);
                Assert.Contains(captured.Messages, message => message.Content == "first full correction");
                Assert.DoesNotContain(captured.Messages, message => message.Content == "later source revision");
                Assert.Equal(1, h.Provider.Frames);
                Assert.NotEqual(TaskExecutionLifecycle.Completed, current.State);
            }
            finally
            {
                releaseFirst.TrySetResult(); releaseNext.TrySetResult();
                var failure = await Record.ExceptionAsync(() => JoinIndependentFixtureCleanupAsync(run, TimeSpan.FromSeconds(5)));
                if (failure is not null && OriginalCauses(failure).Any(cause => !known.Any(expected => ReferenceEquals(expected, cause))))
                    throw failure;
            }
        });
    }

    [Theory]
    [InlineData(null)]
    [InlineData(TaskActionInterruptionPolicy.ReadOnlyCancellable)]
    [InlineData(TaskActionInterruptionPolicy.AtomicCommit)]
    public async Task Explicit_stop_of_held_original_keeps_received_steering_unapplied_and_starts_no_next_request(
        TaskActionInterruptionPolicy? unobservedActionPolicy)
    {
        var h = Harness.Create(temporary: true);
        h.Provider.BindResponse = true; h.Provider.MultipleSteeringResponses = true;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Provider.OnStreamFinally = () => { entered.TrySetResult(); return release.Task; };
        h.Provider.OnStreamCancellation = () => cancelled.TrySetResult();
        var known = new List<Exception>();
        await WithResponseOwnersAsync(h, known, async () =>
        {
            var run = h.RunAsync("original input");
            Task<TaskRunOriginalRunControlResult>? stop = null;
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
                var task = h.Service.CurrentCanonicalTask!;
                var received = await h.Coordinator.SubmitFollowUpAsync(task.TaskId, "retained correction before Stop",
                    TaskFollowUpMode.Steer, null, null, TestContext.Current.CancellationToken);
                TaskPlanNode? unobserved = null;
                if (unobservedActionPolicy is { } policy)
                {
                    // A current-attempt ledger admission has no physical completion witness.
                    // Even a read-only label must not let Stop invent that missing outcome.
                    var action = Guid.NewGuid();
                    var admitted = await h.Coordinator.RegisterActionAsync(task.TaskId, action, null,
                        "Unobserved original action", policy, null, [], TestContext.Current.CancellationToken,
                        expectedAttemptId: h.Provider.ResponseAdmission!.AttemptId);
                    unobserved = Assert.Single(admitted.Plan, node => node.ActionId == action);
                }
                stop = h.Coordinator.StopOriginalRunAsync(task.TaskId, task.ExecutionId, TestContext.Current.CancellationToken);
                await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
                Assert.False(stop.IsCompleted);
                release.TrySetResult();
                // The real response and Dispose close successfully. A withdrawal must not
                // create a new cancellation error by starting later steering/completion work.
                await run.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
                if (unobserved is null)
                {
                    var stopped = await stop.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
                    Assert.Equal(TaskRunOriginalRunControlDisposition.CancelledAfterOriginalClose, stopped.Disposition);
                    Assert.Equal(TaskExecutionLifecycle.Cancelled, stopped.State);
                    Assert.False(stopped.RequiresInspection);
                    Assert.False(stopped.CanResumeUnstartedOriginal);
                    Assert.False(stopped.CanResumeOriginalToolCheckpoint);
                }
                else
                {
                    var stopFailure = await Record.ExceptionAsync(() => stop.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
                    Assert.NotNull(stopFailure);
                    var causes = OriginalCauses(stopFailure!).Where(cause => cause is not AggregateException).ToArray();
                    Assert.NotEmpty(causes);
                    Assert.All(causes, cause =>
                    {
                        Assert.IsType<InvalidOperationException>(cause);
                        Assert.Equal("The stop request completed, but invoked or accepted work needs original inspection before a cancelled task outcome.", cause.Message);
                    });
                    known.AddRange(causes);
                }
                var current = (await h.Coordinator.GetAsync(task.TaskId, TestContext.Current.CancellationToken))!;
                var retained = Assert.Single(current.Steers, steer => steer.Id == received.Steer!.Id);
                Assert.Equal(SteerInstructionState.Received, retained.State);
                Assert.Null(retained.Application);
                Assert.Null(retained.Instruction);
                Assert.True(retained.OriginalInputOnly);
                Assert.Equal(unobserved is null ? TaskExecutionLifecycle.Cancelled : TaskExecutionLifecycle.Suspended, current.State);
                var response = Assert.Single(current.Plan, node => node.ActionId == h.Provider.ResponseAck!.ActualActionId);
                Assert.Equal(TaskPlanNodeState.Completed, response.State);
                if (unobserved is null)
                {
                    Assert.Equal("ORIGINAL_RUN_STOPPED_BY_USER", current.RecoveryObservation!.ReasonCode);
                    Assert.Contains(current.RecoveryHistory, history => history.ObservationId == current.RecoveryObservation.ObservationId);
                }
                else Assert.Equal(unobserved, Assert.Single(current.Plan, node => node.ActionId == unobserved.ActionId));
                Assert.Single(h.Capture.Chat);
                Assert.Equal(1, h.Provider.Frames);
                Assert.Equal(0, h.Workspace.Effects);
            }
            finally
            {
                release.TrySetResult();
                foreach (var pending in new Task?[] { run, stop }.OfType<Task>())
                {
                    var failure = await Record.ExceptionAsync(() => JoinIndependentFixtureCleanupAsync(pending, TimeSpan.FromSeconds(5)));
                    if (failure is not null && OriginalCauses(failure).Where(cause => cause is not AggregateException)
                        .Any(cause => !known.Any(expected => ReferenceEquals(expected, cause))))
                        throw failure;
                }
            }
        });
    }

    [Fact]
    public async Task Oversized_steering_is_rejected_before_any_task_write_or_instruction_acceptance()
    {
        var h = Harness.Create(temporary: true);
        var token = TestContext.Current.CancellationToken;
        var current = await h.Coordinator.BeginAsync(h.Conversation.Id, Guid.NewGuid(), "saved work",
            TaskExecutionDurability.PersistedPlan, [], token);
        await Assert.ThrowsAsync<ArgumentException>(() => h.Coordinator.SubmitFollowUpAsync(current.TaskId,
            new string('x', 32_769), TaskFollowUpMode.Steer, null, null, token));
        var unchanged = (await h.Coordinator.GetAsync(current.TaskId, token))!;
        Assert.Equal(current.PersistenceRevision, unchanged.PersistenceRevision);
        Assert.Empty(unchanged.Steers);
        Assert.Empty(unchanged.Plan);
        Assert.Equal(0, h.Provider.Frames);
        await h.Runtime.CloseAndDrainAsync();
    }

    [Fact]
    public async Task In_memory_task_without_its_actual_live_owner_refuses_steering_before_persistence()
    {
        var h = Harness.Create(temporary: true);
        var token = TestContext.Current.CancellationToken;
        var task = await h.Coordinator.BeginAsync(h.Conversation.Id, Guid.NewGuid(), "retained receipt only",
            TaskExecutionDurability.InMemoryContinuation, [], token);
        var actual = h.Coordinator.SubmitFollowUpAsync(task.TaskId,
            "Keep the bronze clock beside the garden wall.", TaskFollowUpMode.Steer, null, null, token);
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => actual);
        Assert.True(h.Coordinator.IsAcknowledgedOriginalFollowUpInputRefusal(actual));
        Assert.False(h.Coordinator.IsAcknowledgedOriginalFollowUpInputRefusal(Task.FromException<FollowUpDecision>(failure)));
        h.TaskRepository.ResponseRead = Task.FromException<TaskExecutionSnapshot?>(failure);
        var foreignSourceFailure = h.Coordinator.SubmitFollowUpAsync(task.TaskId, "Another ordinary draft.", TaskFollowUpMode.Steer, null, null, token);
        Assert.Same(failure, await Record.ExceptionAsync(() => foreignSourceFailure));
        Assert.False(h.Coordinator.IsAcknowledgedOriginalFollowUpInputRefusal(foreignSourceFailure));
        h.TaskRepository.ResponseRead = null;
        Assert.Contains("draft has not been submitted", failure.Message, StringComparison.Ordinal);
        var unchanged = (await h.Coordinator.GetAsync(task.TaskId, token))!;
        Assert.Equal(task.PersistenceRevision, unchanged.PersistenceRevision);
        Assert.Empty(unchanged.Steers);
        Assert.Empty(unchanged.Plan);
        Assert.Equal(0, h.Provider.Frames);
        await h.Runtime.CloseAndDrainAsync();
    }

    private static async Task AssertNoTemporarySteerPersistenceAsync(SqliteDatabase database, SteeringSqlitePaths paths,
        Guid taskId, params string[] privateMarkers)
    {
        var token = TestContext.Current.CancellationToken;
        await using (var connection = await database.OpenAsync(token))
        {
            await using var row = connection.CreateCommand();
            row.CommandText = "SELECT payload_json FROM task_execution_state WHERE task_id=$task;";
            row.Parameters.AddWithValue("$task", taskId.ToString());
            var payload = Assert.IsType<string>(await row.ExecuteScalarAsync(token));
            foreach (var privateMarker in privateMarkers) Assert.DoesNotContain(privateMarker, payload, StringComparison.Ordinal);
            using var document = JsonDocument.Parse(payload);
            var receipt = Assert.Single(document.RootElement.GetProperty("steers").EnumerateArray());
            Assert.False(receipt.TryGetProperty("instruction", out _));
            Assert.True(receipt.GetProperty("originalInputOnly").GetBoolean());
            await using var journalExists = connection.CreateCommand();
            journalExists.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='task_run_recovery_journal';";
            if (Convert.ToInt64(await journalExists.ExecuteScalarAsync(token)) != 0)
            {
                await using var journal = connection.CreateCommand();
                journal.CommandText = "SELECT COUNT(*) FROM task_run_recovery_journal WHERE task_id=$task;";
                journal.Parameters.AddWithValue("$task", taskId.ToString());
                Assert.Equal(0L, Convert.ToInt64(await journal.ExecuteScalarAsync(token)));
            }
            // Inspect the database and actual write-ahead journal while this connection is
            // still open, before pool retirement can checkpoint/delete prior WAL frames.
            foreach (var path in new[] { paths.DatabasePath, paths.DatabasePath + "-wal" }.Where(File.Exists))
            {
                var bytes = System.Text.Encoding.UTF8.GetString(await File.ReadAllBytesAsync(path, token));
                foreach (var privateMarker in privateMarkers) Assert.DoesNotContain(privateMarker, bytes, StringComparison.Ordinal);
            }
            // Clear only this test database's pool so its owned files can be removed on Windows too.
            SqliteConnection.ClearPool(connection);
        }
    }

    private sealed class SteeringSqlitePaths : IAppPaths
    {
        public string DataDirectory { get; } = Path.Combine(Path.GetTempPath(), "haven-original-steering-" + Guid.NewGuid().ToString("N"));
        public string DatabasePath => Path.Combine(DataDirectory, "steering.db");
        public string BrowserProfileDirectory => Path.Combine(DataDirectory, "browser");
        public string AttachmentsDirectory => Path.Combine(DataDirectory, "attachments");
        public string LogsDirectory => Path.Combine(DataDirectory, "logs");
        public string LegacyStatePath => Path.Combine(DataDirectory, "missing.json");
    }

    private sealed partial class Provider
    {
        // Opt-in multi-request transport for steering tests. Existing single-request
        // fixtures keep their stricter Single assertions and original admission path.
        public bool MultipleSteeringResponses;
        public Action? OnStreamCancellation;
        public Action<int>? OnToolFrameEntered;
    }
}
