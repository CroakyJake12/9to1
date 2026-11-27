using System.Text.Json;
using Haven.Application;
using Haven.Core;
using Xunit;

namespace Haven.Desktop.Tests;

public sealed partial class ChatCanonicalContextProducerTests
{
    [Fact]
    public async Task Held_original_stream_receives_exact_full_steer_only_in_next_request_and_never_in_a_later_turn()
    {
        var h = Harness.Create(temporary: true);
        h.Provider.BindResponse = true; h.Provider.MultipleSteeringResponses = true;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var streamEnds = 0;
        h.Provider.OnStreamFinally = async () =>
        {
            if (Interlocked.Increment(ref streamEnds) == 1) { entered.TrySetResult(); await release.Task; }
        };
        var instruction = "  actually retain password=fictional-steering-input\n" + new string('x', 900) + "\nUse the final exact instruction.  ";
        await WithResponseOwnersAsync(h, [], async () =>
        {
            var run = h.RunAsync("original input");
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
                var first = Assert.Single(h.Capture.Chat).Request;
                var frozen = JsonSerializer.Serialize(first);
                var task = h.Service.CurrentCanonicalTask!;
                var received = await h.Coordinator.SubmitFollowUpAsync(task.TaskId, instruction,
                    TaskFollowUpMode.Steer, null, null, TestContext.Current.CancellationToken);
                var steer = Assert.IsType<SteerInstruction>(received.Steer);
                Assert.Equal(instruction, steer.Instruction);
                Assert.DoesNotContain("fictional-steering-input", steer.Summary, StringComparison.Ordinal);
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
                Assert.Equal(applied, Assert.Single(original.Steers));
                Assert.Null(h.Coordinator.TryGetOriginalResponseActionSource(next.Request with { }));
            }
            finally
            {
                release.TrySetResult();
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

    private sealed partial class Provider
    {
        // Opt-in multi-request transport for steering tests. Existing single-request
        // fixtures keep their stricter Single assertions and original admission path.
        public bool MultipleSteeringResponses;
    }
}
