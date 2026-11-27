using Haven.Application;
using Haven.Core;
using Xunit;

namespace Haven.Desktop.Tests;

public sealed partial class ChatCanonicalContextProducerTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Observed_canonical_queue_without_consumer_refuses_before_effect_and_only_its_exact_call_is_acknowledged(bool replayRefusalAsSourceError)
    {
        var h = Harness.Create(temporary: false);
        h.Conversation = h.Conversation with { Mode = HavenMode.Tasks, Kind = ConversationKind.Task };
        h.Provider.BindResponse = true;
        h.Provider.MultipleSteeringResponses = true;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var closes = 0;
        h.Provider.OnStreamFinally = async () =>
        {
            if (Interlocked.Increment(ref closes) == 1) { entered.TrySetResult(); await release.Task; }
        };
        await WithResponseOwnersAsync(h, [], async () =>
        {
            TaskRunOriginalInitialChatObservationLease? lease = null;
            Task? reader = null;
            var failures = new List<Exception>();
            try
            {
                lease = await h.Service.StartObservedOriginalTaskSendAsync(h.Conversation, "Original Queue readiness proof.",
                    h.Model, EffortLevel.Medium, [], "controlled", "", DuoMode.Solo, h.WorkspaceRoot,
                    null, null, null, CancellationToken.None);
                var observerLease = lease;
                async Task ObserveAsync()
                {
                    await foreach (var item in observerLease.ObserveOriginalEventsAsync()) h.Events.Add(item);
                }
                reader = ObserveAsync();
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
                var context = lease.CurrentAcknowledgedContext!;
                var before = (await h.Coordinator.GetAsync(context.TaskId, TestContext.Current.CancellationToken))!;
                Assert.False(h.Coordinator.HasOriginalQueuedTaskInputOwner);
                Assert.True(h.Service.CanSubmitObservedOriginalTaskFollowUp(lease, TaskFollowUpMode.Steer));
                Assert.False(h.Service.CanSubmitObservedOriginalTaskFollowUp(lease, TaskFollowUpMode.Queue));
                const string queuedText = "Keep this amber window follow-up in the unchanged composer draft.";
                var denied = h.Service.SubmitObservedOriginalTaskFollowUpAsync(lease, queuedText,
                    TaskFollowUpMode.Queue, TestContext.Current.CancellationToken);
                var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => denied);
                Assert.Contains("draft has not been submitted", refusal.Message, StringComparison.Ordinal);
                Assert.True(h.Service.IsAcknowledgedObservedTaskFollowUpInputRefusal(denied));
                Assert.False(h.Service.IsAcknowledgedObservedTaskFollowUpInputRefusal(Task.FromException<FollowUpDecision>(refusal)));
                Assert.False(h.Coordinator.IsAcknowledgedOriginalFollowUpInputRefusal(denied));
                var direct = h.Coordinator.SubmitFollowUpAsync(context.TaskId, queuedText, TaskFollowUpMode.Queue,
                    null, null, TestContext.Current.CancellationToken);
                await Assert.ThrowsAsync<InvalidOperationException>(() => direct);
                Assert.True(h.Coordinator.IsAcknowledgedOriginalFollowUpInputRefusal(direct));
                Assert.False(h.Service.IsAcknowledgedObservedTaskFollowUpInputRefusal(direct));
                Assert.Equal(before.PersistenceRevision,
                    (await h.Coordinator.GetAsync(context.TaskId, TestContext.Current.CancellationToken))!.PersistenceRevision);
                Assert.Empty((await h.Coordinator.GetAsync(context.TaskId, TestContext.Current.CancellationToken))!.Queue);
                Assert.Equal(1, h.Provider.Frames);
                Assert.DoesNotContain(h.Capture.Chat.Single().Request.Messages, message => message.Content == queuedText);

                // The real coordinator's pre-effect input refusal is forwarded only through
                // this actual observed call. It is not inferred from exception type or message.
                var oversized = h.Service.SubmitObservedOriginalTaskFollowUpAsync(lease, new string('x', 32_769),
                    TaskFollowUpMode.Steer, TestContext.Current.CancellationToken);
                await Assert.ThrowsAsync<ArgumentException>(() => oversized);
                Assert.True(h.Service.IsAcknowledgedObservedTaskFollowUpInputRefusal(oversized));
                var sourceFailure = replayRefusalAsSourceError ? refusal : new InvalidOperationException("Controlled actual command source error.");
                h.Authority.BeforeCommandValidation = () => Task.FromException(sourceFailure);
                var failedSource = h.Service.SubmitObservedOriginalTaskFollowUpAsync(lease, "A source failure must remain a failure.",
                    TaskFollowUpMode.Steer, TestContext.Current.CancellationToken);
                Assert.Same(sourceFailure, await Assert.ThrowsAsync<InvalidOperationException>(() => failedSource));
                Assert.False(h.Service.IsAcknowledgedObservedTaskFollowUpInputRefusal(failedSource));
                Assert.Equal(before.PersistenceRevision,
                    (await h.Coordinator.GetAsync(context.TaskId, TestContext.Current.CancellationToken))!.PersistenceRevision);

                // Steer remains genuinely operational while the unsupported Queue action is unavailable.
                var received = await h.Service.SubmitObservedOriginalTaskFollowUpAsync(lease, "Use the exact cedar instruction next.",
                    TaskFollowUpMode.Steer, TestContext.Current.CancellationToken);
                Assert.Equal(SteerInstructionState.Received, received.Steer!.State);
                Assert.Null(received.Steer.Instruction);
            }
            catch (Exception primary) { failures.Add(primary); }
            finally
            {
                release.TrySetResult();
                if (reader is not null)
                    try { await JoinIndependentFixtureCleanupAsync(reader, TimeSpan.FromSeconds(5)); }
                    catch (Exception cleanup) { failures.Add(cleanup); }
                if (lease is not null)
                    try { await JoinIndependentFixtureCleanupAsync(lease.DetachAndDrainAsync(), TimeSpan.FromSeconds(5)); }
                    catch (Exception cleanup) { failures.Add(cleanup); }
            }
            if (failures.Count != 0) throw new AggregateException("Queue assertions and actual original cleanup failures remain retained.", failures);
            Assert.NotNull(lease);
            var terminal = (await h.Coordinator.GetAsync(lease.CurrentAcknowledgedContext!.TaskId, TestContext.Current.CancellationToken))!;
            Assert.Equal(TaskExecutionLifecycle.Completed, terminal.State);
            Assert.Equal(2, h.Provider.Frames);
            Assert.Equal(0, h.Coordinator.LiveOriginalInvocationCount);
            Assert.Equal(SteerInstructionState.Applied, Assert.Single(terminal.Steers).State);
            Assert.Contains(h.Capture.Chat[1].Request.Messages, message => message.Content == "Use the exact cedar instruction next.");
            Assert.Empty(terminal.Queue);
            var stale = h.Service.SubmitObservedOriginalTaskFollowUpAsync(lease, "A stale issued Queue call must still preserve input.",
                TaskFollowUpMode.Queue, TestContext.Current.CancellationToken);
            await Assert.ThrowsAsync<InvalidOperationException>(() => stale);
            Assert.True(h.Service.IsAcknowledgedObservedTaskFollowUpInputRefusal(stale));
            Assert.Equal(terminal.PersistenceRevision,
                (await h.Coordinator.GetAsync(terminal.TaskId, TestContext.Current.CancellationToken))!.PersistenceRevision);
            Assert.Equal(2, h.Provider.Frames);
        });
    }
}
