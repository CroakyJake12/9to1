using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Chat;
using Haven.Infrastructure;
using HavenOS.Home.Core;
using Xunit;

namespace Haven.Desktop.Tests;

public sealed partial class ChatCloudPermissionCallerTests
{
    [AvaloniaFact]
    public async Task Native_task_queue_uses_actual_owner_and_rich_input_refusal_preserves_original_draft()
    {
        await WithNativeTaskFollowUpOwnerAsync(storedQueuePreference: true, async f =>
        {
            var bindings = f.Page.OriginalTaskComposer.Bindings;
            var source = bindings.Source;
            var spaceId = Assert.IsType<Guid>(f.SpaceId);
            const string instruction = "Keep this full queued instruction in the same composer.";
            f.Page.SetDraft(instruction);
            f.Page.OriginalTaskComposer.Input.SetSelection(5, 25);
            var selection = NativeFollowUpSelection(f.Page);
            var before = (await f.Rig.Tasks.GetByContextAsync(f.Page.ConversationId, f.Token))!;
            var conversationWrites = f.Rig.Conversations.Writes;
            var eventCount = f.Rig.Events.Observed.Count;
            Assert.True(f.Rig.Tasks.HasOriginalQueuedTaskInputOwner);
            Assert.True(source.HasQueueAction);
            Assert.True(source.CanQueue);
            Assert.True(bindings.IsActionAvailable("composer.queue"));
            Assert.Equal(TaskFollowUpMode.Queue, source.PreferredSendMode);
            Assert.Equal(SpaceSubmitMode.Queue, f.Preferences.GetSpaceSubmitMode(spaceId, false));

            // Text-only queue admission must not discard a selected rich reference or
            // silently send a different instruction. Keep its exact original metadata.
            var attachments = Assert.IsType<HashSet<Guid>>(typeof(NewChatPage)
                .GetField("_pendingAttachmentIds", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(f.Page));
            var attachment = Guid.NewGuid();
            attachments.Add(attachment);
            Assert.False(source.CanQueue);
            Assert.False(bindings.IsActionAvailable("composer.queue"));
            await Assert.ThrowsAsync<InvalidOperationException>(() => source.Queue().AsTask());
            Assert.Equal(instruction, f.Page.OriginalTaskComposer.Input.Text);
            Assert.Equal(selection, NativeFollowUpSelection(f.Page));
            Assert.Contains(attachment, attachments);
            Assert.Null(f.Page.CanonicalTaskFollowUp);
            var refused = (await f.Rig.Tasks.GetAsync(before.TaskId, f.Token))!;
            Assert.Equal(before.PersistenceRevision, refused.PersistenceRevision);
            Assert.Empty(refused.Queue);
            Assert.Equal(conversationWrites, f.Rig.Conversations.Writes);
            Assert.Equal(eventCount, f.Rig.Events.Observed.Count);

            attachments.Remove(attachment); // Explicit test-user removal of that reference.
            Assert.True(source.CanQueue);
            await bindings.DispatchAsync("composer.queue", null, f.Token);
            var ack = Assert.IsType<FollowUpDecision>(f.Page.CanonicalTaskFollowUp);
            Assert.Equal(TaskFollowUpMode.Queue, ack.Mode);
            Assert.Equal(before.TaskId, ack.Snapshot.TaskId);
            Assert.Equal(before.ExecutionId, ack.Snapshot.ExecutionId);
            var accepted = (await f.Rig.Tasks.GetAsync(before.TaskId, f.Token))!;
            var queued = Assert.Single(accepted.Queue);
            Assert.Equal(instruction, queued.Input!.Instruction);
            Assert.Equal(QueuedFollowUpState.Queued, queued.State);
            Assert.Null(queued.Execution); // The actual resumed outer producer is still held.
            Assert.Equal(string.Empty, f.Page.OriginalTaskComposer.Input.Text);
            Assert.Empty(accepted.Steers);
            Assert.Equal(1, f.Rig.Client.Dispatches);
            Assert.Single(f.Rig.Conversations.Messages, value => value.Role == MessageRole.User);
            await f.Rig.Tasks.RemoveQueuedAsync(before.TaskId, queued.TaskId, f.Token);
        });
    }

    [AvaloniaFact]
    public async Task Native_task_oversized_steer_is_refused_before_effect_and_allows_later_valid_input()
    {
        await WithNativeTaskFollowUpOwnerAsync(storedQueuePreference: false, async f =>
        {
            var bindings = f.Page.OriginalTaskComposer.Bindings;
            var oversized = new string('x', 32_769);
            f.Page.SetDraft(oversized);
            f.Page.OriginalTaskComposer.Input.SetSelection(33, 89);
            var selection = NativeFollowUpSelection(f.Page);
            Assert.Equal(56, selection.Length);
            var before = (await f.Rig.Tasks.GetByContextAsync(f.Page.ConversationId, f.Token))!;
            var conversationWrites = f.Rig.Conversations.Writes;
            var eventCount = f.Rig.Events.Observed.Count;
            var inFlightRequest = Assert.IsType<OllamaChatRequest>(f.Rig.Capture.ApprovedResponseRequest);
            var inFlightAcknowledgment = Assert.IsType<TaskRunOriginalResponseActionAcknowledgment>(f.Rig.Capture.ApprovedResponseAcknowledgment);
            var attempt = Assert.Single(before.Attempts);

            Assert.True(bindings.IsActionAvailable("composer.steer"));
            // The native handler observes this exact service Task's acknowledged pre-effect
            // refusal. A handled refusal is not an accepted-input acknowledgement.
            await bindings.DispatchAsync("composer.steer", null, f.Token);
            Assert.Null(f.Page.CanonicalTaskFollowUp);
            Assert.Equal(oversized, f.Page.OriginalTaskComposer.Input.Text);
            Assert.Equal(selection, NativeFollowUpSelection(f.Page));
            var refusalStatus = Assert.IsType<string>(f.Page.ProjectionState.StatusText);
            Assert.Contains("at most", refusalStatus, StringComparison.Ordinal);
            Assert.Contains("draft has not been submitted", refusalStatus, StringComparison.Ordinal);
            Assert.True(bindings.IsActionAvailable("composer.steer"));
            var refused = (await f.Rig.Tasks.GetByContextAsync(before.ContextId, f.Token))!;
            Assert.Equal(before.PersistenceRevision, refused.PersistenceRevision);
            Assert.Empty(refused.Steers);
            Assert.Empty(refused.Queue);
            Assert.Equal(conversationWrites, f.Rig.Conversations.Writes);
            Assert.Equal(eventCount, f.Rig.Events.Observed.Count);
            Assert.Equal(1, f.Rig.Client.Dispatches);

            const string valid = "Use the complete cedar instruction on the next eligible request.";
            f.Page.SetDraft(valid);
            await bindings.DispatchAsync("composer.steer", null, f.Token);
            var accepted = Assert.IsType<FollowUpDecision>(f.Page.CanonicalTaskFollowUp);
            Assert.Equal(TaskFollowUpMode.Steer, accepted.Mode);
            var acceptedSteer = Assert.IsType<SteerInstruction>(accepted.Steer);
            Assert.Equal(SteerInstructionState.Received, acceptedSteer.State);
            Assert.Null(acceptedSteer.Instruction); // Display receipt does not export private full input.
            Assert.Equal(string.Empty, f.Page.OriginalTaskComposer.Input.Text);
            Assert.Contains("Received", Assert.IsType<string>(f.Page.ProjectionState.StatusText), StringComparison.Ordinal);
            var received = (await f.Rig.Tasks.GetByContextAsync(before.ContextId, f.Token))!;
            Assert.Equal(before.TaskId, received.TaskId);
            Assert.Equal(before.ExecutionId, received.ExecutionId);
            Assert.Equal(valid, Assert.Single(received.Steers).Instruction);
            Assert.Equal(SteerInstructionState.Received, received.Steers[0].State);
            Assert.DoesNotContain(inFlightRequest.Messages, value => value.Content == valid);

            f.ProviderDisposal.TrySetResult();
            await f.Producer.WaitAsync(TimeSpan.FromSeconds(10), f.Token);
            await f.Resumed.WaitAsync(TimeSpan.FromSeconds(10), f.Token);
            var completed = (await f.Rig.Tasks.GetByContextAsync(before.ContextId, f.Token))!;
            Assert.Equal(before.TaskId, completed.TaskId);
            Assert.Equal(before.ExecutionId, completed.ExecutionId);
            Assert.Equal(TaskExecutionLifecycle.Completed, completed.State);
            Assert.Equal(attempt.Id, Assert.Single(completed.Attempts).Id);
            var applied = Assert.Single(completed.Steers);
            Assert.Equal(SteerInstructionState.Applied, applied.State);
            Assert.Equal(2, f.Rig.Client.Dispatches);
            var futureRequest = Assert.IsType<OllamaChatRequest>(f.Rig.Capture.ApprovedResponseRequest);
            var futureAcknowledgment = Assert.IsType<TaskRunOriginalResponseActionAcknowledgment>(f.Rig.Capture.ApprovedResponseAcknowledgment);
            Assert.NotSame(inFlightRequest, futureRequest);
            Assert.NotSame(inFlightAcknowledgment, futureAcknowledgment);
            Assert.Same(inFlightAcknowledgment.OriginalAdmission, futureAcknowledgment.OriginalAdmission);
            Assert.Same(futureRequest, futureAcknowledgment.OriginalRequest);
            Assert.Equal(before.TaskId, futureAcknowledgment.AcknowledgedSnapshot.TaskId);
            Assert.Equal(before.ExecutionId, futureAcknowledgment.AcknowledgedSnapshot.ExecutionId);
            Assert.Equal(attempt.Id, futureRequest.ExecutionContext?.AttemptId);
            Assert.True(futureAcknowledgment.OriginalRegistration.IsCompletedSuccessfully);
            Assert.Equal(SteerInstructionState.Applied, Assert.Single(futureAcknowledgment.AcknowledgedSnapshot.Steers).State);
            Assert.Equal(futureAcknowledgment.ActualActionId, applied.Application?.ResponseActionId);
            Assert.Contains(futureRequest.Messages, value => value.Role == "user" && value.Content == valid);
            Assert.Single(f.Rig.Conversations.Messages, value => value.Role == MessageRole.User);
        });
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Native_task_source_failure_retains_original_cause_through_close_even_when_replaying_a_saved_refusal(bool replayRefusal)
    {
        await WithNativeTaskFollowUpOwnerAsync(storedQueuePreference: false, async f =>
        {
            Exception sourceFailure = new IOException("Controlled actual repository source failed.");
            if (replayRefusal)
            {
                var refused = f.Sessions.SubmitObservedResumedTaskFollowUpAsync(f.Lease, f.ResumeLease, new string('x', 32_769),
                    TaskFollowUpMode.Steer, f.Token);
                sourceFailure = await Assert.ThrowsAsync<ArgumentException>(() => refused);
                Assert.True(f.Sessions.IsAcknowledgedObservedTaskFollowUpInputRefusal(refused));
                Assert.False(f.Sessions.IsAcknowledgedObservedTaskFollowUpInputRefusal(
                    Task.FromException<FollowUpDecision>(sourceFailure)));
            }
            var bindings = f.Page.OriginalTaskComposer.Bindings;
            const string instruction = "Keep this valid draft after the actual source fails.";
            f.Page.SetDraft(instruction);
            f.Page.OriginalTaskComposer.Input.SetSelection(2, 15);
            var selection = NativeFollowUpSelection(f.Page);
            var before = (await f.Rig.Tasks.GetByContextAsync(f.Page.ConversationId, f.Token))!;
            var conversationWrites = f.Rig.Conversations.Writes;
            var eventCount = f.Rig.Events.Observed.Count;
            var originalRead = Task.FromException<TaskExecutionSnapshot?>(sourceFailure);
            f.Rig.TaskRows.OverrideRead = originalRead;
            f.ExpectedCloseCause = sourceFailure;

            var actualCommand = bindings.DispatchAsync("composer.steer", null, f.Token).AsTask();
            var commandFailure = await Record.ExceptionAsync(() => actualCommand.WaitAsync(TimeSpan.FromSeconds(10), f.Token));
            AssertOnlyNativeFollowUpCause(commandFailure, sourceFailure);
            Assert.True(f.Rig.TaskRows.OverrideReadEntered.Task.IsCompletedSuccessfully);
            Assert.Same(originalRead, f.Rig.TaskRows.OverrideRead);
            Assert.False(f.Sessions.IsAcknowledgedObservedTaskFollowUpInputRefusal(actualCommand));
            Assert.Null(f.Page.CanonicalTaskFollowUp);
            Assert.Equal(instruction, f.Page.OriginalTaskComposer.Input.Text);
            Assert.Equal(selection, NativeFollowUpSelection(f.Page));
            f.Rig.TaskRows.OverrideRead = null;
            var unchanged = (await f.Rig.Tasks.GetByContextAsync(before.ContextId, f.Token))!;
            Assert.Equal(before.PersistenceRevision, unchanged.PersistenceRevision);
            Assert.Empty(unchanged.Steers);
            Assert.Empty(unchanged.Queue);
            Assert.Equal(conversationWrites, f.Rig.Conversations.Writes);
            Assert.Equal(eventCount, f.Rig.Events.Observed.Count);
            Assert.Equal(1, f.Rig.Client.Dispatches);
            // Fixture cleanup must observe this SAME cause from the page's original close.
            // Any additional cleanup cause fails the test; matching exception text is irrelevant.
        });
    }

    private static void AssertOnlyNativeFollowUpCause(Exception? observed, Exception exact)
    {
        var retained = Assert.IsAssignableFrom<Exception>(observed);
        var causes = Leaves(retained).ToArray();
        Assert.NotEmpty(causes);
        if (causes.Any(actual => !ReferenceEquals(actual, exact)))
            throw new AggregateException("Unexpected native source or cleanup causes remain retained.", retained);
        Assert.Contains(causes, actual => ReferenceEquals(actual, exact));
    }

    private static (int Caret, int Start, int Length) NativeFollowUpSelection(NewChatPage page) =>
        (page.OriginalTaskComposer.Input.CaretIndex, page.OriginalTaskComposer.Input.SelectionStart,
            page.OriginalTaskComposer.Input.SelectionLength);

    private sealed class NativeFollowUpTestOwner(Rig rig, ChatSessionService sessions, NewChatPage page,
        TaskRunOriginalInitialChatObservationLease lease, TaskRunOriginalResumeObservationLease resumeLease,
        Task producer, Task resumed, TaskCompletionSource providerDisposal, UserPreferencesService preferences, Guid? spaceId)
    {
        internal Rig Rig { get; } = rig;
        internal ChatSessionService Sessions { get; } = sessions;
        internal NewChatPage Page { get; } = page;
        internal TaskRunOriginalInitialChatObservationLease Lease { get; } = lease;
        internal TaskRunOriginalResumeObservationLease ResumeLease { get; } = resumeLease;
        internal Task Producer { get; } = producer;
        internal Task Resumed { get; } = resumed;
        internal TaskCompletionSource ProviderDisposal { get; } = providerDisposal;
        internal UserPreferencesService Preferences { get; } = preferences;
        internal Guid? SpaceId { get; } = spaceId;
        internal CancellationToken Token => TestContext.Current.CancellationToken;
        internal Exception? ExpectedCloseCause;
    }

    private static async Task WithNativeTaskFollowUpOwnerAsync(bool storedQueuePreference, Func<NativeFollowUpTestOwner, Task> assertions)
    {
        var token = TestContext.Current.CancellationToken;
        var timeout = TimeSpan.FromSeconds(10);
        var failures = new List<Exception>();
        var rig = new Rig(temporary: false, originalResponseRegistration: true);
        var offered = rig.Provider.Model.Model with
        {
            Name = rig.Provider.Model.Key,
            Capabilities = new HashSet<ToolCapability> { ToolCapability.Text }
        };
        rig.Client.AvailableModels = [offered];
        var providerDisposal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var directory = Directory.CreateTempSubdirectory("native-task-followup-readiness-").FullName;
        var drafts = new NativeComposerDraftStore();
        NewChatPage? page = null;
        Window? window = null;
        Task? producer = null, initialSend = null, resumed = null;
        NativeFollowUpTestOwner? owner = null;
        try
        {
            var paths = NativeComposerProxy<IAppPaths>((name, _) => name == "get_DataDirectory" ? directory : Path.Combine(directory, name));
            var preferences = new UserPreferencesService(paths);
            ChatSessionService sessions = rig.Service;
            IOllamaClient client = rig.Client;
            Guid? spaceId = null;
            if (storedQueuePreference)
            {
                var registry = new SpaceRegistry(new VersionedAtomicSettingsStore(paths));
                var space = await registry.CreateAsync("Task follow-up preference", cancellationToken: token);
                spaceId = space.Id;
                preferences.SetSpaceSubmitMode(space.Id, SpaceSubmitMode.Queue);
                var guarded = new CompiledComposerGuardedClient(rig.Client, rig.Provider);
                client = guarded;
                sessions = new ChatSessionService(rig.Conversations, guarded, new CapabilityPreflightService(), new Safety(),
                    new WorkspaceToolRuntime(rig.Workspace), new ComputerToolRuntime(new Computer()),
                    taskCoordinator: rig.Tasks, taskToolOwner: rig.ToolOwner, taskProviderContextCapture: rig.Capture,
                    taskCloudPermissionRemediation: rig.Owner);
                sessions.BindOriginalSpacePolicySource(new CompiledComposerSpacePolicySource(registry));
            }
            page = CreateNativeComposerPage(rig, directory, drafts, modelClient: client, sessions: sessions, preferences: preferences);
            await page.OriginalInitialization.WaitAsync(timeout, token);
            page.ConfigureTaskMode();
            if (spaceId is { } actualSpace) await page.AssignSpaceAsync(actualSpace).WaitAsync(timeout, token);
            page.SelectModel(offered);
            window = new Window { Width = 1000, Height = 760, Content = page };
            window.Show();
            await ChatConversationPresentationTests.PumpAsync(window);
            await page.OriginalTaskComposer.InitializeAsync().WaitAsync(timeout, token);
            await page.SubmitOriginalInstructionAsync("Keep the actual original task active for follow-up input.");
            initialSend = (Task)typeof(NewChatPage).GetField("_originalSend", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;
            await initialSend.WaitAsync(timeout, token);
            var waiting = Assert.IsType<ChatCanonicalPermissionWaitingObservation>(page.CanonicalPermissionWaiting);
            var lease = NativeComposerIssuedLease(page);
            Assert.True(sessions.IsIssuedOriginalTaskObservation(lease));
            var initial = (await rig.Tasks.GetByContextAsync(page.ConversationId, token))!;
            Assert.Equal(0, rig.Client.Dispatches);
            await rig.Owner.ApproveOriginalAsync(waiting.PermissionRequest.Id, token);
            var bindings = page.OriginalTaskComposer.Bindings;
            await bindings.DispatchAsync("composer.refresh-task-controls", null, token);
            Assert.True(bindings.IsActionAvailable("composer.resume"));

            // Permission cleanup cannot stand in for a provider invocation. Hold the
            // actual approved continuation's own disposal and prove its response binding.
            rig.Client.RunApprovedOwnedFrame = true;
            rig.Client.OriginalDispose = providerDisposal.Task;
            var responseDisposalEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            rig.Client.NextDisposeEntered = responseDisposalEntered;
            resumed = bindings.DispatchAsync("composer.resume", null, token).AsTask();
            var first = await Task.WhenAny(responseDisposalEntered.Task, resumed).WaitAsync(timeout, token);
            if (ReferenceEquals(first, resumed)) await resumed; // Preserve a real Resume failure instead of masking it with a timeout.
            await responseDisposalEntered.Task.WaitAsync(timeout, token);
            var resumeLease = NativeComposerIssuedResumeLease(page);
            producer = ActualHostedProducer(resumeLease);
            Assert.True(sessions.IsIssuedObservedTaskComposerResume(lease, resumeLease));
            Assert.True(sessions.CanSubmitObservedResumedTaskFollowUp(lease, resumeLease, TaskFollowUpMode.Steer));
            Assert.True(sessions.CanSubmitObservedResumedTaskFollowUp(lease, resumeLease, TaskFollowUpMode.Queue));
            var current = (await rig.Tasks.GetByContextAsync(page.ConversationId, token))!;
            Assert.Equal(initial.TaskId, current.TaskId);
            Assert.Equal(initial.ExecutionId, current.ExecutionId);
            Assert.Equal(TaskExecutionLifecycle.Running, current.State);
            Assert.Single(current.Attempts);
            var request = Assert.IsType<OllamaChatRequest>(rig.Capture.ApprovedResponseRequest);
            var acknowledgment = Assert.IsType<TaskRunOriginalResponseActionAcknowledgment>(rig.Capture.ApprovedResponseAcknowledgment);
            Assert.Equal(current.TaskId, request.ExecutionContext?.TaskId);
            Assert.Equal(current.ExecutionId, request.ExecutionContext?.ExecutionId);
            Assert.Equal(current.TaskId, acknowledgment.AcknowledgedSnapshot.TaskId);
            Assert.Equal(current.ExecutionId, acknowledgment.AcknowledgedSnapshot.ExecutionId);
            Assert.Same(request, acknowledgment.OriginalRequest);
            Assert.Equal(Assert.Single(current.Attempts).Id, acknowledgment.OriginalAdmission.AttemptId);
            Assert.True(acknowledgment.OriginalRegistration.IsCompletedSuccessfully);
            Assert.Equal(TaskPlanNodeState.Running, Assert.Single(current.Plan, node => node.ActionId == acknowledgment.ActualActionId).State);
            Assert.Equal(1, rig.Client.Dispatches);
            Assert.False(producer.IsCompleted);
            owner = new(rig, sessions, page, lease, resumeLease, producer, resumed, providerDisposal, preferences, spaceId);
            await assertions(owner);
        }
        catch (Exception primary) { failures.Add(primary); }
        finally
        {
            rig.TaskRows.OverrideRead = null;
            providerDisposal.TrySetResult();
            if (producer is not null)
                try { await producer.WaitAsync(timeout); }
                catch (Exception cleanup) { failures.Add(cleanup); }
            if (initialSend is not null)
                try { await initialSend.WaitAsync(timeout); }
                catch (Exception cleanup) { failures.Add(cleanup); }
            if (resumed is not null)
                try { await resumed.WaitAsync(timeout); }
                catch (Exception cleanup) { failures.Add(cleanup); }
            // This test fixture also owns the newly composed queue driver. Join its
            // actual cleanup independently after the retained predecessor settles.
            var queueOwners = (System.Collections.IDictionary)typeof(TaskExecutionCoordinator)
                .GetField("_queuedTaskOwners", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(rig.Tasks)!;
            foreach (var actualOwner in queueOwners.Values)
            {
                if (actualOwner?.GetType().GetField("Driver", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .GetValue(actualOwner) is Task queueDriver)
                    try { await queueDriver.WaitAsync(timeout); }
                    catch (Exception cleanup) { failures.Add(cleanup); }
            }
            if (page is not null)
            {
                try
                {
                    page.RequestRetirement();
                    var close = page.CloseAndDrainAsync();
                    var closeFailure = await Record.ExceptionAsync(() => close.WaitAsync(timeout));
                    Assert.Same(close, page.CloseAndDrainAsync());
                    if (owner?.ExpectedCloseCause is { } exact)
                    {
                        AssertOnlyNativeFollowUpCause(closeFailure, exact);
                    }
                    else if (closeFailure is not null) failures.Add(closeFailure);
                }
                catch (Exception cleanup) { failures.Add(cleanup); }
            }
            if (window is not null)
                try { window.Content = null; window.Close(); }
                catch (Exception cleanup) { failures.Add(cleanup); }
            try { await rig.DisposeAsync(); }
            catch (Exception cleanup) { failures.Add(cleanup); }
            try { Directory.Delete(directory, true); }
            catch (Exception cleanup) { failures.Add(cleanup); }
        }
        if (failures.Count != 0)
            throw new AggregateException("Native follow-up assertions and original cleanup failures remain retained.", failures);
    }
}
