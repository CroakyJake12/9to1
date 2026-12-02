using System.Collections;
using System.Reflection;
using Haven.Application;
using Haven.Core;
using Haven.Infrastructure;
using Haven.Infrastructure.Tests;
using Xunit;

namespace Haven.Desktop.Tests;

// Real canonical Chat/Task source owners, fresh scope checks, real iterator settlement
// and SQLite where stated. Provider bodies and actors are controlled CPU fixtures.
public sealed partial class ChatCloudPermissionCallerTests
{
    [Fact]
    public async Task Queued_owner_waits_for_original_dispose_then_runs_exact_saved_children_once_after_view_close()
    {
        var token = TestContext.Current.CancellationToken;
        await using var rig = NewQueuedRig();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Client.OriginalDispose = release.Task;
        var conversation = await PersistInitialTaskConversationAsync(rig);
        var lease = await StartInitialTaskObservationAsync(rig.Service, rig, conversation, token);
        try
        {
            await rig.Client.DisposeEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            var parent = (await rig.Tasks.GetByContextAsync(conversation.Id, token))!;
            const string first = "  First exact queued objective.\nKeep indentation and every word.  ";
            const string second = "Second separate objective.";
            var one = await rig.Service.SubmitObservedOriginalTaskFollowUpAsync(lease, first, TaskFollowUpMode.Queue, token);
            var two = await rig.Service.SubmitObservedOriginalTaskFollowUpAsync(lease, second, TaskFollowUpMode.Queue, token);
            Assert.True(rig.Tasks.HasOriginalQueuedTaskInputOwner);
            var driver = QueuedDriver(rig.Tasks, parent.TaskId);
            var saved = (await rig.Tasks.GetAsync(parent.TaskId, token))!;
            Assert.Equal(new[] { first, second }, saved.Queue.Select(item => item.Input!.Instruction));
            Assert.All(saved.Queue, item => Assert.Null(item.Execution));
            Assert.Single(rig.Conversations.Messages, item => item.Role == MessageRole.User);
            Assert.False(driver.IsCompleted);
            // Repeated enqueue notifications must keep the actual same drain, not launch siblings.
            typeof(TaskExecutionCoordinator).GetMethod("StartOriginalQueueDrain", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(rig.Tasks, new object[] { saved });
            Assert.Same(driver, QueuedDriver(rig.Tasks, parent.TaskId));
            lease.RequestOriginalObservationRetirement();
            await lease.DetachAndDrainAsync();
            Assert.False(driver.IsCompleted);
            rig.Client.OriginalDispose = null;
            release.SetResult();
            await InitialHostedProducer(lease).WaitAsync(TimeSpan.FromSeconds(10), token);
            await driver.WaitAsync(TimeSpan.FromSeconds(10), token);
            var finished = (await rig.Tasks.GetAsync(parent.TaskId, token))!;
            Assert.All(finished.Queue, item => Assert.Equal(QueuedFollowUpState.Completed, item.State));
            Assert.Equal(new[] { "same initial hosted input", first, second },
                rig.Conversations.Messages.Where(item => item.Role == MessageRole.User).Select(item => item.Content));
            Assert.Equal(3, rig.Client.Dispatches);
            Assert.Equal(3, rig.Policy.Grants.Count); // Each distinct Task/run acquired its own exact test grant.
            foreach (var queued in finished.Queue)
            {
                var child = (await rig.Tasks.GetAsync(queued.TaskId, token))!;
                Assert.Equal(TaskExecutionLifecycle.Completed, child.State);
                Assert.Equal(conversation.Id, child.ContextId);
                Assert.Equal(queued.Execution!.ExecutionId, child.ExecutionId);
                Assert.Equal(parent.TaskId, child.ParentQueuedFollowUp!.OwnerTaskId);
                Assert.Equal(queued.Input!.Revision, child.ParentQueuedFollowUp.InputRevision);
                Assert.Contains(rig.Conversations.Messages, value => value.Id == queued.Execution.UserMessageId &&
                    value.Content == queued.Input.Instruction);
            }
            Assert.Null(one.QueuedTask!.Input);
            Assert.Null(two.QueuedTask!.Input); // Public ACK does not export private payload.
        }
        finally
        {
            rig.Client.OriginalDispose = null;
            release.TrySetResult();
            await lease.DetachAndDrainAsync();
            _ = await Record.ExceptionAsync(() => InitialHostedProducer(lease));
        }
    }

    [Fact]
    public async Task Queued_owner_user_Stop_fences_children_before_predecessor_cleanup()
    {
        var token = TestContext.Current.CancellationToken;
        await using var rig = NewQueuedRig();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Client.OriginalDispose = release.Task;
        var conversation = await PersistInitialTaskConversationAsync(rig);
        var lease = await StartInitialTaskObservationAsync(rig.Service, rig, conversation, token);
        try
        {
            await rig.Client.DisposeEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            var reply = await rig.Service.SubmitObservedOriginalTaskFollowUpAsync(lease, "Never start after Stop", TaskFollowUpMode.Queue, token);
            var driver = QueuedDriver(rig.Tasks, reply.Snapshot.TaskId);
            var fenced = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            rig.Tasks.SnapshotChanged += (_, value) =>
            { if (value.TaskId == reply.Snapshot.TaskId && value.QueueStopRequestedAt is not null) fenced.TrySetResult(); };
            var stopping = rig.Service.StopObservedOriginalTaskAsync(lease, token);
            await fenced.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            Assert.False(stopping.IsCompleted);
            rig.Client.OriginalDispose = null;
            release.SetResult();
            _ = await stopping.WaitAsync(TimeSpan.FromSeconds(10), token);
            _ = await Record.ExceptionAsync(() => driver.WaitAsync(TimeSpan.FromSeconds(10), token));
            var parent = (await rig.Tasks.GetAsync(reply.Snapshot.TaskId, token))!;
            var item = Assert.Single(parent.Queue);
            Assert.NotNull(parent.QueueStopRequestedAt);
            Assert.Equal(QueuedFollowUpState.Cancelled, item.State);
            Assert.Null(item.Execution);
            Assert.Null(await rig.Tasks.GetAsync(item.TaskId, token));
            Assert.Single(rig.Conversations.Messages, value => value.Role == MessageRole.User);
            Assert.Equal(1, rig.Client.Dispatches);
        }
        finally
        {
            rig.Client.OriginalDispose = null;
            release.TrySetResult();
            await lease.DetachAndDrainAsync();
            _ = await Record.ExceptionAsync(() => InitialHostedProducer(lease));
        }
    }

    [Fact]
    public async Task Queued_owner_rechecks_fresh_permission_and_preserves_the_exact_blocked_child()
    {
        var token = TestContext.Current.CancellationToken;
        await using var rig = NewQueuedRig();
        Guid? permittedTask = null;
        rig.Capture.BeforeSyntheticScope = (snapshot, candidate) =>
        {
            permittedTask ??= snapshot.TaskId;
            if (snapshot.TaskId == permittedTask)
                rig.Policy.Grant(TaskRunCentralCloudUsePermissionSource.ScopeFor(snapshot.OwnerBinding!, candidate));
        };
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Client.OriginalDispose = release.Task;
        var conversation = await PersistInitialTaskConversationAsync(rig);
        var lease = await StartInitialTaskObservationAsync(rig.Service, rig, conversation, token);
        try
        {
            await rig.Client.DisposeEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            var accepted = await rig.Service.SubmitObservedOriginalTaskFollowUpAsync(lease, "Separate permission scope", TaskFollowUpMode.Queue, token);
            var driver = QueuedDriver(rig.Tasks, accepted.Snapshot.TaskId);
            rig.Client.OriginalDispose = null;
            release.SetResult();
            await driver.WaitAsync(TimeSpan.FromSeconds(10), token);
            var inspected = Assert.Single(await rig.Tasks.InspectQueuedFollowUpsAsync(accepted.Snapshot.TaskId,
                accepted.Snapshot.ExecutionId, token));
            Assert.Equal(QueuedFollowUpState.Blocked, inspected.Entry.State);
            Assert.NotNull(inspected.Entry.Execution);
            Assert.NotNull(inspected.Child);
            Assert.Equal(TaskExecutionLifecycle.Suspended, inspected.Child.State);
            Assert.Empty(inspected.Child.Attempts);
            Assert.Empty(inspected.Child.Plan);
            Assert.Equal(TaskRunOriginalSettlementOutcome.NoAttemptAdmissionWasInvoked,
                inspected.Child.RecoveryObservation!.SettlementOutcome);
            Assert.Equal(1, rig.Client.Dispatches);
            Assert.Equal(2, rig.Client.StreamDisposals); // The child's guarded wrapper really ran and closed, without a provider frame.
            Assert.Single(rig.Policy.Grants);
            Assert.Contains(rig.RemediationRows.Rows.Values, request => request.ExecutionId == inspected.Child.ExecutionId);
            await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Tasks.MarkQueuedTaskStateAsync(
                accepted.Snapshot.TaskId, inspected.Entry.TaskId, QueuedFollowUpState.Completed, "invented", token));
            var controls = await rig.Tasks.GetOriginalRunControlAvailabilityAsync(accepted.Snapshot.TaskId,
                accepted.Snapshot.ExecutionId, token);
            Assert.True(controls.CanStop); // A genuine permission wait must remain cancellable.
            var stopped = await rig.Service.StopObservedOriginalTaskAsync(lease, token);
            Assert.Equal(TaskRunOriginalRunControlDisposition.QueuedFollowUpsStopped, stopped.Disposition);
            Assert.Equal(QueuedFollowUpState.Cancelled, Assert.Single((await rig.Tasks.GetAsync(
                accepted.Snapshot.TaskId, token))!.Queue).State);
            Assert.Equal(1, rig.Client.Dispatches);
        }
        finally
        {
            rig.Client.OriginalDispose = null;
            release.TrySetResult();
            await lease.DetachAndDrainAsync();
            _ = await Record.ExceptionAsync(() => InitialHostedProducer(lease));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Queued_owner_Stop_does_not_turn_unissued_permission_or_unknown_failure_into_no_effects(bool unissuedAsk)
    {
        var token = TestContext.Current.CancellationToken;
        await using var rig = NewQueuedRig();
        Guid? first = null;
        rig.Capture.BeforeSyntheticScope = (snapshot, candidate) =>
        {
            first ??= snapshot.TaskId;
            if (snapshot.TaskId == first)
                rig.Policy.Grant(TaskRunCentralCloudUsePermissionSource.ScopeFor(snapshot.OwnerBinding!, candidate));
            else if (unissuedAsk)
                throw new TaskRunCloudPermissionRequiredException(rig.Policy.Evaluate(
                    TaskRunCentralCloudUsePermissionSource.ScopeFor(snapshot.OwnerBinding!, candidate),
                    CapabilityRiskClass.Consequential, requiresPermission: true, "Caller-created Ask has no original issuer custody."));
            else throw new IOException("Unknown provider wrapper outcome must stay inspectable.");
        };
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Client.OriginalDispose = release.Task;
        var conversation = await PersistInitialTaskConversationAsync(rig);
        var lease = await StartInitialTaskObservationAsync(rig.Service, rig, conversation, token);
        try
        {
            await rig.Client.DisposeEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            var accepted = await rig.Service.SubmitObservedOriginalTaskFollowUpAsync(lease, "Keep uncertain child custody", TaskFollowUpMode.Queue, token);
            rig.Client.OriginalDispose = null;
            release.SetResult();
            _ = await Record.ExceptionAsync(() => QueuedDriver(rig.Tasks, accepted.Snapshot.TaskId)
                .WaitAsync(TimeSpan.FromSeconds(10), token));
            var before = Assert.Single(await rig.Tasks.InspectQueuedFollowUpsAsync(
                accepted.Snapshot.TaskId, accepted.Snapshot.ExecutionId, token));
            Assert.Equal(QueuedFollowUpState.Blocked, before.Entry.State);
            Assert.NotNull(before.Child);
            Assert.Empty(before.Child.Attempts); // Empty saved rows alone must never become a Stop/absence witness.
            Assert.Equal(TaskExecutionLifecycle.Suspended, before.Child.State);
            Assert.DoesNotContain(rig.RemediationRows.Rows.Values, value => value.ExecutionId == before.Child.ExecutionId);
            var failure = await Record.ExceptionAsync(() => rig.Service.StopObservedOriginalTaskAsync(lease, token));
            Assert.NotNull(failure);
            var after = Assert.Single(await rig.Tasks.InspectQueuedFollowUpsAsync(
                accepted.Snapshot.TaskId, accepted.Snapshot.ExecutionId, token));
            Assert.Equal(QueuedFollowUpState.Blocked, after.Entry.State);
            Assert.Equal(TaskExecutionLifecycle.Suspended, after.Child!.State);
            Assert.Equal(before.Entry.Execution, after.Entry.Execution);
            Assert.Equal(1, rig.Client.Dispatches);
        }
        finally
        {
            rig.Client.OriginalDispose = null;
            release.TrySetResult();
            await lease.DetachAndDrainAsync();
            _ = await Record.ExceptionAsync(() => InitialHostedProducer(lease));
        }
    }

    [Fact]
    public async Task Queued_owner_changed_conversation_scope_refuses_before_child_Begin_and_retains_input()
    {
        var token = TestContext.Current.CancellationToken;
        await using var rig = NewQueuedRig();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Client.OriginalDispose = release.Task;
        var conversation = await PersistInitialTaskConversationAsync(rig);
        var lease = await StartInitialTaskObservationAsync(rig.Service, rig, conversation, token);
        try
        {
            await rig.Client.DisposeEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            var accepted = await rig.Service.SubmitObservedOriginalTaskFollowUpAsync(lease, "Retained exact objective", TaskFollowUpMode.Queue, token);
            var driver = QueuedDriver(rig.Tasks, accepted.Snapshot.TaskId);
            rig.Tasks.SnapshotChanged += (_, value) =>
            { if (value.TaskId == accepted.Snapshot.TaskId && value.Queue.Any(item => item.Execution is not null))
                rig.Conversations.Current = rig.Conversations.Current! with { IsArchived = true }; };
            rig.Client.OriginalDispose = null;
            release.SetResult();
            Assert.NotNull(await Record.ExceptionAsync(() => driver.WaitAsync(TimeSpan.FromSeconds(10), token)));
            var parent = (await rig.Tasks.GetAsync(accepted.Snapshot.TaskId, token))!;
            var queued = Assert.Single(parent.Queue);
            Assert.Equal(QueuedFollowUpState.Blocked, queued.State);
            Assert.Equal("Retained exact objective", queued.Input!.Instruction);
            Assert.NotNull(queued.Execution); // Intent was durably claimed, not erased after refusal.
            Assert.Null(await rig.Tasks.GetAsync(queued.TaskId, token));
            Assert.Equal(1, rig.Client.Dispatches);
        }
        finally
        {
            rig.Client.OriginalDispose = null;
            release.TrySetResult();
            await lease.DetachAndDrainAsync();
            _ = await Record.ExceptionAsync(() => InitialHostedProducer(lease));
        }
    }

    [Fact]
    public async Task Queued_owner_SQLite_lost_claim_acknowledgement_survives_restart_without_dispatch_or_replay()
    {
        var token = TestContext.Current.CancellationToken;
        using var database = await CompactionTestDatabase.CreateAsync(token);
        var physical = new TaskExecutionRepository(database.Database);
        var uncertain = new LostQueuedClaimAcknowledgement(physical);
        await using var rig = NewQueuedRig(uncertain);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Client.OriginalDispose = release.Task;
        var conversation = await PersistInitialTaskConversationAsync(rig);
        var lease = await StartInitialTaskObservationAsync(rig.Service, rig, conversation, token);
        try
        {
            await rig.Client.DisposeEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            var accepted = await rig.Service.SubmitObservedOriginalTaskFollowUpAsync(lease, "Do not duplicate this operation", TaskFollowUpMode.Queue, token);
            var driver = QueuedDriver(rig.Tasks, accepted.Snapshot.TaskId);
            rig.Client.OriginalDispose = null;
            release.SetResult();
            Assert.NotNull(await Record.ExceptionAsync(() => driver.WaitAsync(TimeSpan.FromSeconds(10), token)));
            Assert.True(uncertain.CommitAcknowledgementLost);
            var reopened = new TaskExecutionRepository(database.Database);
            await using var restarted = NewQueuedRig(reopened);
            var before = (await reopened.GetAsync(accepted.Snapshot.TaskId, token))!;
            var originalClaim = Assert.Single(before.Queue);
            Assert.NotNull(originalClaim.Execution);
            Assert.Equal("Do not duplicate this operation", originalClaim.Input!.Instruction);
            var observation = Assert.Single(await restarted.Tasks.InspectQueuedFollowUpsAsync(before.TaskId, before.ExecutionId, token));
            Assert.Null(observation.Child);
            Assert.Contains("original", observation.Blocker!, StringComparison.OrdinalIgnoreCase);
            Assert.False(restarted.Tasks.HasOriginalQueuedTaskInputOwner);
            Assert.Equal(0, restarted.Client.Dispatches);
            Assert.Null(await reopened.GetAsync(originalClaim.TaskId, token));
            var after = (await reopened.GetAsync(before.TaskId, token))!;
            Assert.Equal(before.PersistenceRevision, after.PersistenceRevision);
            Assert.Equal(originalClaim.Execution, Assert.Single(after.Queue).Execution);
        }
        finally
        {
            rig.Client.OriginalDispose = null;
            release.TrySetResult();
            await lease.DetachAndDrainAsync();
            _ = await Record.ExceptionAsync(() => InitialHostedProducer(lease));
        }
    }

    [Fact]
    public async Task Queued_owner_SQLite_pending_input_remains_inspectable_without_original_factory_after_restart()
    {
        var token = TestContext.Current.CancellationToken;
        using var database = await CompactionTestDatabase.CreateAsync(token);
        var repository = new TaskExecutionRepository(database.Database);
        await using var rig = NewQueuedRig(repository);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Client.OriginalDispose = release.Task;
        var conversation = await PersistInitialTaskConversationAsync(rig);
        var lease = await StartInitialTaskObservationAsync(rig.Service, rig, conversation, token);
        try
        {
            await rig.Client.DisposeEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            var accepted = await rig.Service.SubmitObservedOriginalTaskFollowUpAsync(lease, "Survive an absent original owner", TaskFollowUpMode.Queue, token);
            await using var restarted = NewQueuedRig(new TaskExecutionRepository(database.Database));
            var current = (await restarted.Tasks.GetAsync(accepted.Snapshot.TaskId, token))!;
            var item = Assert.Single(await restarted.Tasks.InspectQueuedFollowUpsAsync(current.TaskId, current.ExecutionId, token));
            Assert.Equal(QueuedFollowUpState.Queued, item.Entry.State);
            Assert.Equal("Survive an absent original owner", item.Entry.Input!.Instruction);
            Assert.Null(item.Entry.Execution);
            Assert.Contains("after restart", item.Blocker!, StringComparison.Ordinal);
            Assert.Contains("permission", item.Blocker!, StringComparison.Ordinal);
            Assert.Equal(0, restarted.Client.Dispatches);
            Assert.False(restarted.Tasks.HasOriginalQueuedTaskInputOwner);
            var stop = rig.Service.StopObservedOriginalTaskAsync(lease, token);
            rig.Client.OriginalDispose = null;
            release.SetResult();
            _ = await stop.WaitAsync(TimeSpan.FromSeconds(10), token);
            _ = await Record.ExceptionAsync(() => QueuedDriver(rig.Tasks, current.TaskId));
        }
        finally
        {
            rig.Client.OriginalDispose = null;
            release.TrySetResult();
            await lease.DetachAndDrainAsync();
            _ = await Record.ExceptionAsync(() => InitialHostedProducer(lease));
        }
    }

    [Theory]
    [InlineData("confirmed-conflict")]
    [InlineData("lost-acknowledgement")]
    [InlineData("changed-node")]
    [InlineData("contested")]
    public async Task Queued_owner_SQLite_Stop_and_original_response_terminal_keep_exact_write_custody(string mode)
    {
        var token = TestContext.Current.CancellationToken;
        using var database = await CompactionTestDatabase.CreateAsync(token);
        var physical = new TaskExecutionRepository(database.Database);
        var witness = new QueuedResponseTerminalWitness(physical, mode);
        await using var rig = NewQueuedRig(witness);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Client.OriginalDispose = release.Task;
        var conversation = await PersistInitialTaskConversationAsync(rig);
        var lease = await StartInitialTaskObservationAsync(rig.Service, rig, conversation, token);
        try
        {
            await rig.Client.DisposeEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            var accepted = await rig.Service.SubmitObservedOriginalTaskFollowUpAsync(lease, "Never dispatch after the competing Stop", TaskFollowUpMode.Queue, token);
            rig.Client.OriginalDispose = null;
            release.SetResult();
            await witness.ResponseEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            var withdrawn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var cancellationWitness = rig.Client.OriginalStreamToken.Register(() => withdrawn.TrySetResult());
            var stopping = rig.Service.StopObservedOriginalTaskAsync(lease, token);
            await witness.StopCommitted.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            await withdrawn.Task.WaitAsync(TimeSpan.FromSeconds(10), token); // Actual producer withdrawal precedes its lifetime cancellation.
            Assert.False(stopping.IsCompleted); // Actual response write is still owned and held.
            witness.ReleaseResponse.SetResult();
            var failure = await Record.ExceptionAsync(() => stopping.WaitAsync(TimeSpan.FromSeconds(10), token));
            _ = await Record.ExceptionAsync(() => QueuedDriver(rig.Tasks, accepted.Snapshot.TaskId)
                .WaitAsync(TimeSpan.FromSeconds(10), token));
            var current = (await physical.GetAsync(accepted.Snapshot.TaskId, token))!;
            Assert.NotNull(current.QueueStopRequestedAt);
            var queued = Assert.Single(current.Queue);
            Assert.Equal(QueuedFollowUpState.Cancelled, queued.State);
            Assert.Null(queued.Execution);
            Assert.Null(await physical.GetAsync(queued.TaskId, token));
            Assert.Equal(1, rig.Client.Dispatches);
            Assert.Equal(1, rig.Client.StreamDisposals);
            if (mode == "confirmed-conflict")
            {
                Assert.Null(failure);
                Assert.Equal(TaskExecutionLifecycle.Cancelled, current.State);
                Assert.Equal(TaskPlanNodeState.Completed, Assert.Single(current.Plan).State);
                Assert.Equal(2, witness.ResponseWrites);
                Assert.Equal(1, witness.ConfirmedConflicts);
            }
            else
            {
                Assert.NotNull(failure);
                Assert.NotEqual(TaskExecutionLifecycle.Cancelled, current.State);
                if (mode == "lost-acknowledgement")
                {
                    Assert.Contains("lost the original response acknowledgement", failure.ToString(), StringComparison.Ordinal);
                    Assert.Contains(witness.LostAcknowledgement, new AggregateException(failure).Flatten().InnerExceptions);
                    Assert.Equal(2, witness.ResponseWrites); // The uncertain committed retry is never reissued.
                    Assert.Equal(1, witness.ConfirmedConflicts);
                    Assert.Equal(TaskPlanNodeState.Completed, Assert.Single(current.Plan).State);
                }
                else if (mode == "changed-node")
                {
                    Assert.Contains("response graph node changed", failure.ToString(), StringComparison.Ordinal);
                    Assert.Equal(1, witness.ResponseWrites);
                    Assert.Equal(1, witness.ConfirmedConflicts);
                    Assert.Equal(TaskPlanNodeState.Cancelled, Assert.Single(current.Plan).State);
                }
                else
                {
                    Assert.Contains("eight confirmed no-write conflicts", failure.ToString(), StringComparison.Ordinal);
                    Assert.Equal(8, witness.ResponseWrites);
                    Assert.Equal(8, witness.ConfirmedConflicts);
                    Assert.Equal(TaskPlanNodeState.Running, Assert.Single(current.Plan).State);
                }
            }
        }
        finally
        {
            witness.ReleaseResponse.TrySetResult();
            rig.Client.OriginalDispose = null;
            release.TrySetResult();
            var cleanupFailure = await Record.ExceptionAsync(async () => await lease.DetachAndDrainAsync());
            var producerFailure = await Record.ExceptionAsync(() => InitialHostedProducer(lease));
            if (mode == "confirmed-conflict") Assert.Null(cleanupFailure);
            else
            {
                var expected = mode == "lost-acknowledgement" ? "lost the original response acknowledgement"
                    : mode == "changed-node" ? "response graph node changed" : "eight confirmed no-write conflicts";
                Assert.NotNull(cleanupFailure);
                Assert.NotNull(producerFailure);
                Assert.Contains(expected, cleanupFailure.ToString(), StringComparison.Ordinal);
                Assert.Contains(expected, producerFailure.ToString(), StringComparison.Ordinal);
                if (mode == "lost-acknowledgement")
                    Assert.Contains(witness.LostAcknowledgement, new AggregateException(cleanupFailure).Flatten().InnerExceptions);
            }
        }
    }

    [Fact]
    public async Task Queued_owner_active_child_Stop_joins_its_exact_source_and_prevents_the_next_child()
    {
        var token = TestContext.Current.CancellationToken;
        await using var rig = NewQueuedRig();
        var parentDisposal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var childEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var childRelease = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var bodies = 0;
        rig.Capture.ApprovedProviderBody = _ =>
        {
            if (Interlocked.Increment(ref bodies) == 1) return Task.FromResult(false);
            childEntered.TrySetResult();
            return childRelease.Task; // Genuine already-acquired body settles at its supported boundary.
        };
        rig.Client.OriginalDispose = parentDisposal.Task;
        var conversation = await PersistInitialTaskConversationAsync(rig);
        var lease = await StartInitialTaskObservationAsync(rig.Service, rig, conversation, token);
        try
        {
            await rig.Client.DisposeEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            var first = await rig.Service.SubmitObservedOriginalTaskFollowUpAsync(lease, "Running child", TaskFollowUpMode.Queue, token);
            var second = await rig.Service.SubmitObservedOriginalTaskFollowUpAsync(lease, "Must remain unstarted", TaskFollowUpMode.Queue, token);
            var parentId = first.Snapshot.TaskId;
            var driver = QueuedDriver(rig.Tasks, parentId);
            rig.Client.OriginalDispose = null;
            parentDisposal.SetResult();
            await childEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            var observed = await rig.Tasks.GetOriginalRunControlAvailabilityAsync(parentId, first.Snapshot.ExecutionId, token);
            Assert.True(observed.CanStop);
            var fenced = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            rig.Tasks.SnapshotChanged += (_, value) =>
            { if (value.TaskId == parentId && value.QueueStopRequestedAt is not null) fenced.TrySetResult(); };
            var stopping = rig.Service.StopObservedOriginalTaskAsync(lease, token);
            await fenced.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            Assert.False(stopping.IsCompleted);
            childRelease.SetResult(false);
            var result = await stopping.WaitAsync(TimeSpan.FromSeconds(10), token);
            await driver.WaitAsync(TimeSpan.FromSeconds(10), token);
            Assert.Equal(TaskRunOriginalRunControlDisposition.QueuedFollowUpsStopped, result.Disposition);
            Assert.False(result.RequiresInspection);
            var parent = (await rig.Tasks.GetAsync(parentId, token))!;
            Assert.All(parent.Queue, item => Assert.Equal(QueuedFollowUpState.Cancelled, item.State));
            Assert.Equal(TaskExecutionLifecycle.Cancelled, (await rig.Tasks.GetAsync(first.QueuedTask!.TaskId, token))!.State);
            Assert.Null(await rig.Tasks.GetAsync(second.QueuedTask!.TaskId, token));
            Assert.Equal(2, rig.Client.Dispatches);
            Assert.Equal(2, rig.Client.StreamDisposals);
        }
        finally
        {
            rig.Client.OriginalDispose = null;
            parentDisposal.TrySetResult();
            childRelease.TrySetResult(false);
            await lease.DetachAndDrainAsync();
            _ = await Record.ExceptionAsync(() => InitialHostedProducer(lease));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Queued_owner_SQLite_Stop_retries_only_a_confirmed_no_write_conflict(bool loseAcknowledgement)
    {
        var token = TestContext.Current.CancellationToken;
        using var database = await CompactionTestDatabase.CreateAsync(token);
        var physical = new TaskExecutionRepository(database.Database);
        var instrumented = new QueuedStopCompareExchangeWitness(physical, loseAcknowledgement);
        await using var rig = NewQueuedRig(instrumented);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Client.OriginalDispose = release.Task;
        var conversation = await PersistInitialTaskConversationAsync(rig);
        var lease = await StartInitialTaskObservationAsync(rig.Service, rig, conversation, token);
        try
        {
            await rig.Client.DisposeEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            var accepted = await rig.Service.SubmitObservedOriginalTaskFollowUpAsync(lease, "Retain Stop through contention", TaskFollowUpMode.Queue, token);
            var fenced = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            rig.Tasks.SnapshotChanged += (_, value) =>
            { if (value.TaskId == accepted.Snapshot.TaskId && value.QueueStopRequestedAt is not null) fenced.TrySetResult(); };
            var stopping = rig.Service.StopObservedOriginalTaskAsync(lease, token);
            if (loseAcknowledgement)
            {
                var failure = await Record.ExceptionAsync(() => stopping.WaitAsync(TimeSpan.FromSeconds(10), token));
                Assert.NotNull(failure);
                Assert.Contains("lost the Stop acknowledgement", failure.ToString(), StringComparison.Ordinal);
                Assert.Equal(1, instrumented.StopWrites); // A possibly committed write is never retried.
            }
            else
            {
                await fenced.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
                Assert.Equal(2, instrumented.StopWrites);
                Assert.Equal(1, instrumented.ConfirmedConflicts);
                Assert.False(stopping.IsCompleted); // Actual predecessor cleanup is still held.
            }
            var durable = (await physical.GetAsync(accepted.Snapshot.TaskId, token))!;
            Assert.NotNull(durable.QueueStopRequestedAt);
            Assert.Equal(QueuedFollowUpState.Cancelled, Assert.Single(durable.Queue).State);
            rig.Client.OriginalDispose = null;
            release.SetResult();
            if (!loseAcknowledgement) _ = await stopping.WaitAsync(TimeSpan.FromSeconds(10), token);
            _ = await Record.ExceptionAsync(() => QueuedDriver(rig.Tasks, accepted.Snapshot.TaskId).WaitAsync(TimeSpan.FromSeconds(10), token));
            Assert.Equal(1, rig.Client.Dispatches);
            Assert.Null(await physical.GetAsync(accepted.QueuedTask!.TaskId, token));
        }
        finally
        {
            rig.Client.OriginalDispose = null;
            release.TrySetResult();
            await lease.DetachAndDrainAsync();
            _ = await Record.ExceptionAsync(() => InitialHostedProducer(lease));
        }
    }

    [Fact]
    public async Task Queued_owner_full_32_input_pass_joins_each_child_and_finishes_the_last_slot()
    {
        var token = TestContext.Current.CancellationToken;
        await using var rig = NewQueuedRig();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Client.OriginalDispose = release.Task;
        var conversation = await PersistInitialTaskConversationAsync(rig);
        var lease = await StartInitialTaskObservationAsync(rig.Service, rig, conversation, token);
        try
        {
            await rig.Client.DisposeEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            var parent = (await rig.Tasks.GetByContextAsync(conversation.Id, token))!;
            var instructions = Enumerable.Range(0, 32).Select(index => $"Exact bounded follow-up {index}.").ToArray();
            foreach (var instruction in instructions)
                await rig.Service.SubmitObservedOriginalTaskFollowUpAsync(lease, instruction, TaskFollowUpMode.Queue, token);
            var saved = (await rig.Tasks.GetAsync(parent.TaskId, token))!;
            Assert.Equal(instructions, saved.Queue.Select(item => item.Input!.Instruction));
            Assert.All(saved.Queue, item => Assert.Null(item.Execution));
            Assert.Equal(1, rig.Client.Dispatches);
            rig.Client.OriginalDispose = null;
            release.SetResult();
            await QueuedDriver(rig.Tasks, parent.TaskId).WaitAsync(TimeSpan.FromSeconds(30), token);
            var completed = (await rig.Tasks.GetAsync(parent.TaskId, token))!;
            Assert.Equal(32, completed.Queue.Count);
            Assert.All(completed.Queue, item => Assert.Equal(QueuedFollowUpState.Completed, item.State));
            Assert.Equal(32, completed.Queue.Select(item => item.TaskId).Distinct().Count());
            Assert.Equal(32, completed.Queue.Select(item => item.Execution!.ExecutionId).Distinct().Count());
            Assert.Equal(33, rig.Client.Dispatches);
            Assert.Equal(33, rig.Client.StreamDisposals);
            Assert.Equal(instructions, rig.Conversations.Messages.Where(item => item.Role == MessageRole.User).Skip(1)
                .Select(item => item.Content));
        }
        finally
        {
            rig.Client.OriginalDispose = null;
            release.TrySetResult();
            await lease.DetachAndDrainAsync();
            _ = await Record.ExceptionAsync(() => InitialHostedProducer(lease));
        }
    }

    [Fact]
    public async Task Queued_owner_refuses_late_live_admission_after_the_original_drain_has_settled()
    {
        var token = TestContext.Current.CancellationToken;
        using var database = await CompactionTestDatabase.CreateAsync(token);
        var physical = new TaskExecutionRepository(database.Database);
        var delayed = new DelayedQueuedSubmission(physical);
        await using var rig = NewQueuedRig(delayed);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Client.OriginalDispose = release.Task;
        var conversation = await PersistInitialTaskConversationAsync(rig);
        var lease = await StartInitialTaskObservationAsync(rig.Service, rig, conversation, token);
        try
        {
            await rig.Client.DisposeEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            var first = await rig.Service.SubmitObservedOriginalTaskFollowUpAsync(lease, "The accepted child", TaskFollowUpMode.Queue, token);
            delayed.Parent = first.Snapshot.TaskId;
            Task<FollowUpDecision>? actualLate = null;
            var late = delayed.WithDelayedSubmissionAsync(() => actualLate =
                rig.Service.SubmitObservedOriginalTaskFollowUpAsync(lease, "Keep this late draft", TaskFollowUpMode.Queue, token));
            await delayed.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            var driver = QueuedDriver(rig.Tasks, first.Snapshot.TaskId);
            rig.Client.OriginalDispose = null;
            release.SetResult();
            await InitialHostedProducer(lease).WaitAsync(TimeSpan.FromSeconds(10), token);
            await driver.WaitAsync(TimeSpan.FromSeconds(10), token);
            delayed.Release.SetResult();
            await Assert.ThrowsAsync<InvalidOperationException>(() => late);
            Assert.NotNull(actualLate);
            Assert.True(rig.Service.IsAcknowledgedObservedTaskFollowUpInputRefusal(actualLate));
            await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Tasks.SubmitFollowUpAsync(
                first.Snapshot.TaskId, "A direct late draft", TaskFollowUpMode.Queue, null, null, token));
            var current = (await physical.GetAsync(first.Snapshot.TaskId, token))!;
            Assert.Equal(QueuedFollowUpState.Completed, Assert.Single(current.Queue).State);
            Assert.Equal(2, rig.Client.Dispatches);
            Assert.Same(driver, QueuedDriver(rig.Tasks, first.Snapshot.TaskId));

            // Inspection must reject a child rebound to a different predecessor run,
            // even if all other saved task/context/child execution IDs still match.
            var child = (await physical.GetAsync(first.QueuedTask!.TaskId, token))!;
            await physical.UpsertAsync(child with
            {
                ParentQueuedFollowUp = child.ParentQueuedFollowUp! with { OwnerExecutionId = Guid.NewGuid() },
                PersistenceRevision = child.PersistenceRevision + 1
            }, token);
            await Assert.ThrowsAsync<InvalidDataException>(() => rig.Tasks.InspectQueuedFollowUpsAsync(
                current.TaskId, current.ExecutionId, token));
        }
        finally
        {
            delayed.Release.TrySetResult();
            rig.Client.OriginalDispose = null;
            release.TrySetResult();
            await lease.DetachAndDrainAsync();
            _ = await Record.ExceptionAsync(() => InitialHostedProducer(lease));
        }
    }

    [Theory]
    [InlineData(QueuedFollowUpState.Admitting, false)]
    [InlineData(QueuedFollowUpState.Running, false)]
    [InlineData(QueuedFollowUpState.Admitting, true)]
    [InlineData(QueuedFollowUpState.Running, true)]
    public async Task Queued_owner_SQLite_claim_and_running_retry_only_confirmed_no_write(
        QueuedFollowUpState phase, bool loseAcknowledgement)
    {
        var token = TestContext.Current.CancellationToken;
        using var database = await CompactionTestDatabase.CreateAsync(token);
        var physical = new TaskExecutionRepository(database.Database);
        var instrumented = new QueuedChildCheckpointWitness(physical, phase, loseAcknowledgement);
        await using var rig = NewQueuedRig(instrumented);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Client.OriginalDispose = release.Task;
        var conversation = await PersistInitialTaskConversationAsync(rig);
        var lease = await StartInitialTaskObservationAsync(rig.Service, rig, conversation, token);
        try
        {
            await rig.Client.DisposeEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            var accepted = await rig.Service.SubmitObservedOriginalTaskFollowUpAsync(lease, "One fixed child intent", TaskFollowUpMode.Queue, token);
            rig.Client.OriginalDispose = null;
            release.SetResult();
            var error = await Record.ExceptionAsync(() => QueuedDriver(rig.Tasks, accepted.Snapshot.TaskId)
                .WaitAsync(TimeSpan.FromSeconds(10), token));
            var parent = (await physical.GetAsync(accepted.Snapshot.TaskId, token))!;
            var row = Assert.Single(parent.Queue);
            Assert.NotNull(row.Execution);
            Assert.Single(instrumented.Intents.Distinct());
            if (loseAcknowledgement)
            {
                Assert.NotNull(error);
                Assert.Contains("lost the child checkpoint acknowledgement", error.ToString(), StringComparison.Ordinal);
                Assert.Equal(1, instrumented.CheckpointWrites);
                Assert.Equal(0, instrumented.ConfirmedConflicts);
                Assert.Equal(QueuedFollowUpState.Blocked, row.State);
                Assert.Equal(1, rig.Client.Dispatches); // No child provider call follows uncertain Begin/claim acknowledgement.
            }
            else
            {
                Assert.Null(error);
                Assert.Equal(2, instrumented.CheckpointWrites);
                Assert.Equal(1, instrumented.ConfirmedConflicts);
                Assert.Equal(QueuedFollowUpState.Completed, row.State);
                Assert.Equal(2, rig.Client.Dispatches);
                var child = (await physical.GetAsync(row.TaskId, token))!;
                Assert.Equal(row.Execution.ExecutionId, child.ExecutionId);
                Assert.Equal(parent.ExecutionId, child.ParentQueuedFollowUp!.OwnerExecutionId);
            }
        }
        finally
        {
            rig.Client.OriginalDispose = null;
            release.TrySetResult();
            await lease.DetachAndDrainAsync();
            _ = await Record.ExceptionAsync(() => InitialHostedProducer(lease));
        }
    }

    private sealed class QueuedResponseTerminalWitness(TaskExecutionRepository inner, string mode)
        : ITaskExecutionRepository, ITaskExecutionCompareExchangeRepository
    {
        public int ResponseWrites;
        public int ConfirmedConflicts;
        public IOException LostAcknowledgement { get; } = new("Synthetic transport lost the original response acknowledgement after the actual SQLite commit.");
        public TaskCompletionSource ResponseEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseResponse { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource StopCommitted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private static bool IsResponse(TaskExecutionSnapshot snapshot) => snapshot.State == TaskExecutionLifecycle.Running
            && snapshot.Plan.Count == 1 && snapshot.Plan[0].State == TaskPlanNodeState.Completed;
        private async Task<int> BeforeWriteAsync(TaskExecutionSnapshot snapshot, CancellationToken token)
        {
            if (!IsResponse(snapshot)) return 0;
            var number = Interlocked.Increment(ref ResponseWrites);
            if (number == 1)
            {
                ResponseEntered.SetResult();
                await ReleaseResponse.Task.WaitAsync(token);
            }
            if (mode == "changed-node" || mode == "contested")
            {
                var current = (await inner.GetAsync(snapshot.TaskId, token))!;
                await inner.UpsertAsync(current with
                {
                    PersistenceRevision = current.PersistenceRevision + 1,
                    Plan = mode == "changed-node" ? current.Plan.Select(node => node with { State = TaskPlanNodeState.Cancelled }).ToArray() : current.Plan,
                    UpdatedAt = current.UpdatedAt.AddTicks(1)
                }, token);
            }
            return number;
        }
        public async Task UpsertAsync(TaskExecutionSnapshot snapshot, CancellationToken token)
        {
            var number = await BeforeWriteAsync(snapshot, token);
            await inner.UpsertAsync(snapshot, token);
            AfterCommit(snapshot, number);
        }
        public async Task<bool> TryUpsertAsync(TaskExecutionSnapshot snapshot, CancellationToken token)
        {
            var number = await BeforeWriteAsync(snapshot, token);
            var committed = await inner.TryUpsertAsync(snapshot, token);
            if (!committed && number != 0) Interlocked.Increment(ref ConfirmedConflicts);
            if (committed) AfterCommit(snapshot, number);
            return committed;
        }
        private void AfterCommit(TaskExecutionSnapshot snapshot, int responseNumber)
        {
            if (snapshot.QueueStopRequestedAt is not null) StopCommitted.TrySetResult();
            if (responseNumber != 0 && mode == "lost-acknowledgement")
                throw LostAcknowledgement;
        }
        public Task<TaskExecutionSnapshot?> GetAsync(Guid id, CancellationToken token) => inner.GetAsync(id, token);
        public Task<TaskExecutionSnapshot?> GetByContextAsync(Guid id, CancellationToken token) => inner.GetByContextAsync(id, token);
        public Task<IReadOnlyList<TaskExecutionSnapshot>> GetResumableAsync(CancellationToken token) => inner.GetResumableAsync(token);
    }

    private sealed class DelayedQueuedSubmission(ITaskExecutionRepository inner) : ITaskExecutionRepository
    {
        private readonly AsyncLocal<bool> _submission = new();
        private int _reads;
        public Guid Parent;
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<FollowUpDecision> WithDelayedSubmissionAsync(Func<Task<FollowUpDecision>> submit)
        {
            _submission.Value = true;
            try { return await submit(); }
            finally { _submission.Value = false; }
        }
        public async Task<TaskExecutionSnapshot?> GetAsync(Guid id, CancellationToken token)
        {
            // First read is the real outer Chat eligibility check. Hold the next
            // inner read only in this exact call, leaving the owning drain free.
            if (_submission.Value && id == Parent && Interlocked.Increment(ref _reads) == 2)
            {
                Entered.SetResult();
                await Release.Task.WaitAsync(token);
            }
            return await inner.GetAsync(id, token);
        }
        public Task UpsertAsync(TaskExecutionSnapshot snapshot, CancellationToken token) => inner.UpsertAsync(snapshot, token);
        public Task<TaskExecutionSnapshot?> GetByContextAsync(Guid id, CancellationToken token) => inner.GetByContextAsync(id, token);
        public Task<IReadOnlyList<TaskExecutionSnapshot>> GetResumableAsync(CancellationToken token) => inner.GetResumableAsync(token);
    }

    private sealed class QueuedChildCheckpointWitness(TaskExecutionRepository inner, QueuedFollowUpState phase,
        bool loseAcknowledgement) : ITaskExecutionRepository, ITaskExecutionCompareExchangeRepository
    {
        public int CheckpointWrites;
        public int ConfirmedConflicts;
        public List<QueuedFollowUpExecution> Intents { get; } = [];
        public Task UpsertAsync(TaskExecutionSnapshot snapshot, CancellationToken token) => inner.UpsertAsync(snapshot, token);
        public async Task<bool> TryUpsertAsync(TaskExecutionSnapshot snapshot, CancellationToken token)
        {
            var checkpoint = snapshot.Queue.SingleOrDefault(item => item.State == phase && item.Execution is not null);
            if (checkpoint is not null)
            {
                CheckpointWrites++;
                Intents.Add(checkpoint.Execution!);
                if (CheckpointWrites == 1 && !loseAcknowledgement)
                {
                    var current = (await inner.GetAsync(snapshot.TaskId, token))!;
                    await inner.UpsertAsync(current with
                    {
                        PersistenceRevision = current.PersistenceRevision + 1,
                        UpdatedAt = current.UpdatedAt.AddTicks(1)
                    }, token);
                    var rejected = await inner.TryUpsertAsync(snapshot, token);
                    Assert.False(rejected);
                    ConfirmedConflicts++;
                    return rejected;
                }
            }
            var committed = await inner.TryUpsertAsync(snapshot, token);
            if (committed && checkpoint is not null && CheckpointWrites == 1 && loseAcknowledgement)
                throw new IOException("Synthetic transport lost the child checkpoint acknowledgement after the actual SQLite commit.");
            return committed;
        }
        public Task<TaskExecutionSnapshot?> GetAsync(Guid id, CancellationToken token) => inner.GetAsync(id, token);
        public Task<TaskExecutionSnapshot?> GetByContextAsync(Guid id, CancellationToken token) => inner.GetByContextAsync(id, token);
        public Task<IReadOnlyList<TaskExecutionSnapshot>> GetResumableAsync(CancellationToken token) => inner.GetResumableAsync(token);
    }

    private static Rig NewQueuedRig(ITaskExecutionRepository? repository = null)
    {
        var rig = new Rig(temporary: false, originalResponseRegistration: true, taskRepository: repository);
        rig.Capture.AskDuringCapture = false;
        rig.Client.RunApprovedOwnedFrame = true;
        // Explicit controlled actor consent for EACH exact Task/run; production never
        // auto-grants a child scope merely because the predecessor was approved.
        rig.Capture.BeforeSyntheticScope = (snapshot, candidate) =>
            rig.Policy.Grant(TaskRunCentralCloudUsePermissionSource.ScopeFor(snapshot.OwnerBinding!, candidate));
        return rig;
    }

    private static Task QueuedDriver(TaskExecutionCoordinator coordinator, Guid parentTask)
    {
        var owners = Assert.IsAssignableFrom<IDictionary>(typeof(TaskExecutionCoordinator)
            .GetField("_queuedTaskOwners", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(coordinator));
        var actualOwner = owners[parentTask] ?? throw new InvalidOperationException("No actual queue owner was published.");
        return Assert.IsAssignableFrom<Task>(actualOwner.GetType().GetField("Driver",
            BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(actualOwner));
    }

    private sealed class QueuedStopCompareExchangeWitness(TaskExecutionRepository inner, bool loseAcknowledgement)
        : ITaskExecutionRepository, ITaskExecutionCompareExchangeRepository
    {
        public int StopWrites;
        public int ConfirmedConflicts;
        public Task UpsertAsync(TaskExecutionSnapshot snapshot, CancellationToken token) => inner.UpsertAsync(snapshot, token);
        public async Task<bool> TryUpsertAsync(TaskExecutionSnapshot snapshot, CancellationToken token)
        {
            if (snapshot.QueueStopRequestedAt is not null)
            {
                StopWrites++;
                if (StopWrites == 1 && !loseAcknowledgement)
                {
                    // An actual independent SQLite checkpoint wins first, without changing
                    // task/run/owner or any effect. The stale Stop CAS must report zero rows.
                    var before = (await inner.GetAsync(snapshot.TaskId, token))!;
                    await inner.UpsertAsync(before with
                    {
                        PersistenceRevision = before.PersistenceRevision + 1,
                        UpdatedAt = before.UpdatedAt.AddTicks(1)
                    }, token);
                    var rejected = await inner.TryUpsertAsync(snapshot, token);
                    Assert.False(rejected);
                    ConfirmedConflicts++;
                    return rejected;
                }
            }
            var committed = await inner.TryUpsertAsync(snapshot, token);
            if (committed && snapshot.QueueStopRequestedAt is not null && StopWrites == 1 && loseAcknowledgement)
                throw new IOException("Synthetic transport lost the Stop acknowledgement after the actual SQLite commit.");
            return committed;
        }
        public Task<TaskExecutionSnapshot?> GetAsync(Guid id, CancellationToken token) => inner.GetAsync(id, token);
        public Task<TaskExecutionSnapshot?> GetByContextAsync(Guid id, CancellationToken token) => inner.GetByContextAsync(id, token);
        public Task<IReadOnlyList<TaskExecutionSnapshot>> GetResumableAsync(CancellationToken token) => inner.GetResumableAsync(token);
    }

    private sealed class LostQueuedClaimAcknowledgement(ITaskExecutionRepository inner) : ITaskExecutionRepository
    {
        public bool CommitAcknowledgementLost;
        public async Task UpsertAsync(TaskExecutionSnapshot snapshot, CancellationToken token)
        {
            var lose = !CommitAcknowledgementLost && snapshot.Queue.Any(item => item.Execution is not null);
            await inner.UpsertAsync(snapshot, token);
            if (lose)
            {
                CommitAcknowledgementLost = true;
                throw new IOException("Synthetic transport lost the acknowledgement after the actual SQLite claim commit.");
            }
        }
        public Task<TaskExecutionSnapshot?> GetAsync(Guid id, CancellationToken token) => inner.GetAsync(id, token);
        public Task<TaskExecutionSnapshot?> GetByContextAsync(Guid id, CancellationToken token) => inner.GetByContextAsync(id, token);
        public Task<IReadOnlyList<TaskExecutionSnapshot>> GetResumableAsync(CancellationToken token) => inner.GetResumableAsync(token);
    }
}
