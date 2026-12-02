using System.ComponentModel;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Views.Pages.Tasks;
using Haven.Desktop.HavenUI.Backend;
using HavenOS.Apps.Spaces.Tasks;
using Xunit;

namespace Haven.Desktop.Tests;

public sealed partial class ChatCloudPermissionCallerTests
{
    [AvaloniaFact]
    public async Task Authored_task_header_pauses_and_resumes_the_same_original_after_its_real_permission_decision()
    {
        var token = TestContext.Current.CancellationToken;
        await using var rig = new Rig(temporary: false);
        await rig.RunAsync(tools: false);
        var initial = rig.Service.CurrentCanonicalTask!;
        var user = Assert.Single(rig.Conversations.Messages, message => message.Role == MessageRole.User);
        var request = Assert.Single(rig.Stream, item => item.Kind == ChatStreamEventKind.PermissionRequired).PermissionRequest!;
        var widget = await CreateHeaderWidgetAsync(rig);
        using var loader = CreateHeaderLoader();
        var root = LoadHeaderDocument(loader, widget);
        var window = new Window { Width = 420, Height = 720, Content = root };
        var heldActor = new TaskCompletionSource<AuthenticatedResourceActor?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var observedPending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        PropertyChangedEventHandler onPending = (_, _) =>
        {
            if (widget.TryGetValue("HeaderState", out var state) && Equals(state, "Pausing…"))
                observedPending.TrySetResult();
        };
        widget.PropertyChanged += onPending;
        try
        {
            window.Show(); PumpHeader(window);
            var pause = HeaderButton(root, "space-task-pause");
            var resume = HeaderButton(root, "space-task-resume");
            var stop = HeaderButton(root, "space-task-stop");
            Assert.Equal("Waiting for approval", HeaderState(root));
            Assert.True(pause.IsVisible); Assert.True(pause.IsEffectivelyEnabled);
            Assert.False(resume.IsVisible); Assert.True(stop.IsEffectivelyEnabled);
            Assert.True(HeaderButton(root, "space-task-refresh").IsEffectivelyEnabled);
            rig.Actors.OriginalRead = heldActor.Task;
            pause.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, pause));
            var pausing = loader.WhenActionsIdleAsync();
            await observedPending.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            PumpHeader(window);
            Assert.False(pausing.IsCompleted); Assert.False(heldActor.Task.IsCompleted);
            Assert.Equal("Pausing…", HeaderState(root));
            Assert.False(pause.IsEffectivelyEnabled); Assert.False(stop.IsEffectivelyEnabled);
            Assert.Null(widget.AcknowledgedOriginalRunControl);
            rig.Actors.OriginalRead = null;
            heldActor.SetResult(rig.Actors.Current);
            await pausing.WaitAsync(TimeSpan.FromSeconds(10), token);
            PumpHeader(window);
            Assert.Equal(TaskRunOriginalRunControlKind.Pause, widget.AcknowledgedOriginalRunControl!.Kind);
            Assert.Equal(initial.TaskId, widget.AcknowledgedOriginalRunControl.CanonicalTaskContext.TaskId);
            Assert.Equal(initial.ExecutionId, widget.AcknowledgedOriginalRunControl.CanonicalTaskContext.ExecutionId);
            Assert.Equal("Paused", HeaderState(root));
            Assert.False(pause.IsVisible); Assert.True(resume.IsVisible);
            Assert.False(resume.IsEffectivelyEnabled); // Pausing did not approve the request.
            Assert.Equal(0, rig.Client.Dispatches);

            await rig.Owner.ApproveOriginalAsync(request.Id, token);
            await widget.DispatchAsync("task.refresh", null, token);
            PumpHeader(window);
            Assert.True(resume.IsEffectivelyEnabled);
            rig.Client.RunApprovedOwnedFrame = true;
            resume.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, resume));
            await loader.WhenActionsIdleAsync().WaitAsync(TimeSpan.FromSeconds(10), token);
            PumpHeader(window);
            var completed = (await rig.Tasks.GetAsync(initial.TaskId, token))!;
            Assert.Equal(TaskExecutionLifecycle.Completed, completed.State);
            Assert.Equal(initial.TaskId, completed.TaskId);
            Assert.Equal(initial.ExecutionId, completed.ExecutionId);
            Assert.Equal("Completed", HeaderState(root));
            Assert.Equal(user, Assert.Single(rig.Conversations.Messages, message => message.Role == MessageRole.User));
            Assert.Equal(1, rig.Client.Dispatches);
            Assert.False(stop.IsEffectivelyEnabled);
        }
        finally
        {
            widget.PropertyChanged -= onPending;
            rig.Actors.OriginalRead = null; heldActor.TrySetResult(rig.Actors.Current);
            await loader.WhenActionsIdleAsync();
            widget.RequestRetirement(); await widget.CloseAndDrainAsync();
            window.Content = null; window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Authored_task_header_stop_retains_the_same_task_history_queue_and_unsent_draft()
    {
        var token = TestContext.Current.CancellationToken;
        await using var rig = new Rig(temporary: false);
        await rig.RunAsync(tools: false);
        var initial = rig.Service.CurrentCanonicalTask!;
        var recordedQueue = await RecordPriorQueuedFollowUpAsync(rig, initial, "retained queued instruction", token);
        var widget = await CreateHeaderWidgetAsync(rig);
        using var loader = CreateHeaderLoader();
        var root = LoadHeaderDocument(loader, widget);
        var window = new Window { Width = 420, Height = 720, Content = root };
        try
        {
            window.Show(); PumpHeader(window);
            widget.OriginalComposer.Source.Draft = "Keep this unsent correction";
            var permissionTrigger = HeaderButton(root, "task-permission-review-trigger");
            var permissionCard = OverviewControl(root, "space-task-authored-container-34");
            Assert.True(widget.TryGetValue("HasPermissionReview", out var initialReview) && initialReview is true);
            Assert.True(widget.TryGetValue("CanReviewPermission", out var initialReviewAction) && initialReviewAction is true);
            Assert.True(permissionCard.IsVisible);
            Assert.True(permissionTrigger.IsEffectivelyVisible);
            Assert.Same(window, TopLevel.GetTopLevel(permissionTrigger));
            Assert.Contains(permissionTrigger, window.GetVisualDescendants());
            var stop = HeaderButton(root, "space-task-stop");
            Assert.True(stop.IsEffectivelyEnabled);
            stop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, stop));
            await loader.WhenActionsIdleAsync().WaitAsync(TimeSpan.FromSeconds(10), token);
            PumpHeader(window);
            var ack = widget.AcknowledgedOriginalRunControl!;
            Assert.Equal(TaskRunOriginalRunControlKind.Stop, ack.Kind);
            Assert.Equal(TaskRunOriginalRunControlDisposition.CancelledAfterOriginalClose, ack.Disposition);
            var stopped = (await rig.Tasks.GetAsync(initial.TaskId, token))!;
            Assert.Equal(TaskExecutionLifecycle.Cancelled, stopped.State);
            Assert.Equal(initial.TaskId, stopped.TaskId); Assert.Equal(initial.ExecutionId, stopped.ExecutionId);
            Assert.Equal(initial.PromptSummary, stopped.PromptSummary);
            var cancelledQueue = Assert.Single(stopped.Queue);
            Assert.NotNull(stopped.QueueStopRequestedAt);
            Assert.Equal(QueuedFollowUpState.Cancelled, cancelledQueue.State);
            Assert.Equal("Stopped by the user before queued child admission.", cancelledQueue.Blocker);
            Assert.Equal(recordedQueue.TaskId, cancelledQueue.TaskId);
            Assert.Equal(recordedQueue.OwnerTaskId, cancelledQueue.OwnerTaskId);
            Assert.Equal(recordedQueue.OriginatingExecutionId, cancelledQueue.OriginatingExecutionId);
            Assert.Equal(recordedQueue.Summary, cancelledQueue.Summary);
            Assert.Equal(recordedQueue.Input, cancelledQueue.Input);
            Assert.Equal(recordedQueue.CreationOrder, cancelledQueue.CreationOrder);
            Assert.Equal(recordedQueue.Position, cancelledQueue.Position);
            Assert.Equal(recordedQueue.DependencyTaskId, cancelledQueue.DependencyTaskId);
            Assert.Equal(recordedQueue.CreatedAt, cancelledQueue.CreatedAt);
            Assert.Equal(recordedQueue.IdempotencyKey, cancelledQueue.IdempotencyKey);
            Assert.True(cancelledQueue.UpdatedAt >= recordedQueue.UpdatedAt);
            Assert.Null(cancelledQueue.Execution);
            Assert.Null(await rig.Tasks.GetAsync(cancelledQueue.TaskId, token));
            Assert.Equal("Keep this unsent correction", widget.OriginalComposer.Source.Draft);
            Assert.Equal("Stopped", HeaderState(root));
            Assert.False(stop.IsEffectivelyEnabled);
            Assert.False(HeaderButton(root, "space-task-resume").IsVisible);
            Assert.False(HeaderButton(root, "space-task-pause").IsVisible);
            Assert.Null(await rig.Tasks.ReadOriginalTaskPermissionReviewAsync(initial.TaskId, initial.ExecutionId, token));
            Assert.True(widget.TryGetValue("HasPermissionReview", out var hasReview));
            Assert.False(Assert.IsType<bool>(hasReview));
            Assert.True(widget.TryGetValue("CanReviewPermission", out var canReview));
            Assert.False(Assert.IsType<bool>(canReview));
            Assert.False(permissionCard.IsVisible);
            // CUI retains the authored child while removing its hidden card from layout.
            // A detached descendant can report IsEffectivelyVisible=true; the actual
            // mounted tree and current binding establish that this request is withdrawn.
            Assert.Null(TopLevel.GetTopLevel(permissionTrigger));
            Assert.DoesNotContain(permissionTrigger, window.GetVisualDescendants());
            Assert.Equal(0, rig.Client.Dispatches);
            await Assert.ThrowsAsync<InvalidOperationException>(() => widget.DispatchAsync("task.resume-original", null, token).AsTask());
        }
        finally
        {
            await loader.WhenActionsIdleAsync();
            widget.RequestRetirement(); await widget.CloseAndDrainAsync();
            window.Content = null; window.Close();
        }
    }

    [AvaloniaFact]
    public async Task A_failed_task_header_publication_still_joins_the_acquired_original_pause_and_retains_its_ack()
    {
        var token = TestContext.Current.CancellationToken;
        await using var rig = new Rig(temporary: false);
        await rig.RunAsync(tools: false);
        var initial = rig.Service.CurrentCanonicalTask!;
        var widget = await CreateHeaderWidgetAsync(rig);
        using var loader = CreateHeaderLoader();
        var root = LoadHeaderDocument(loader, widget);
        var window = new Window { Width = 600, Height = 720, Content = root };
        var heldActor = new TaskCompletionSource<AuthenticatedResourceActor?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var observedPending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exact = new IOException("controlled task header publication failure");
        var failedPublication = false;
        PropertyChangedEventHandler failPending = (_, _) =>
        {
            if (!failedPublication && widget.TryGetValue("HeaderState", out var state) && Equals(state, "Pausing…"))
            {
                failedPublication = true;
                observedPending.TrySetResult();
                throw exact;
            }
        };
        widget.PropertyChanged += failPending;
        try
        {
            window.Show(); PumpHeader(window);
            rig.Actors.OriginalRead = heldActor.Task;
            var pause = HeaderButton(root, "space-task-pause");
            pause.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, pause));
            var action = loader.WhenActionsIdleAsync();
            await observedPending.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            Assert.False(action.IsCompleted); Assert.False(heldActor.Task.IsCompleted);
            Assert.Null(widget.AcknowledgedOriginalRunControl);
            rig.Actors.OriginalRead = null; heldActor.SetResult(rig.Actors.Current);
            var failure = await Record.ExceptionAsync(() => action.WaitAsync(TimeSpan.FromSeconds(10), token));
            Assert.NotNull(failure);
            Assert.Contains(Leaves(failure!), error => ReferenceEquals(error, exact));
            var ack = Assert.IsType<TaskRunOriginalRunControlResult>(widget.AcknowledgedOriginalRunControl);
            Assert.Equal(TaskRunOriginalRunControlKind.Pause, ack.Kind);
            Assert.Equal(initial.TaskId, ack.CanonicalTaskContext.TaskId);
            Assert.Equal(initial.ExecutionId, ack.CanonicalTaskContext.ExecutionId);
            Assert.Equal(TaskExecutionLifecycle.Suspended, ack.State);
            Assert.Equal(0, rig.Client.Dispatches);
        }
        finally
        {
            widget.PropertyChanged -= failPending;
            rig.Actors.OriginalRead = null; heldActor.TrySetResult(rig.Actors.Current);
            _ = await Record.ExceptionAsync(() => loader.WhenActionsIdleAsync());
            widget.RequestRetirement();
            var closeFailure = await Record.ExceptionAsync(() => widget.CloseAndDrainAsync());
            if (failedPublication)
            {
                Assert.NotNull(closeFailure);
                Assert.Contains(Leaves(closeFailure!), error => ReferenceEquals(error, exact));
            }
            window.Content = null; window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Authored_task_views_and_details_preserve_the_same_composer_draft_selection_and_recorded_task()
    {
        var token = TestContext.Current.CancellationToken;
        await using var rig = new Rig(temporary: false);
        await rig.RunAsync(tools: false);
        var initial = rig.Service.CurrentCanonicalTask!;
        var recordedQueue = await RecordPriorQueuedFollowUpAsync(rig, initial, "Keep this queued instruction", token);
        var widget = await CreateHeaderWidgetAsync(rig);
        var composer = widget.OriginalComposer;
        using var loader = CreateOverviewLoader(widget);
        var root = LoadHeaderDocument(loader, widget);
        var window = new Window { Width = 420, Height = 900, Content = root };
        try
        {
            window.Show(); PumpHeader(window);
            composer.Source.Draft = "Keep this unsent correction";
            PumpHeader(window);
            var input = Assert.Single(AuthoredCuiControls.Enumerate(root).OfType<TextBox>(),
                control => AutomationProperties.GetAutomationId(control) == "composer-input");
            composer.Input.SetSelection(5, 9);
            var selection = (composer.Input.SelectionStart, composer.Input.SelectionLength, composer.Input.CaretIndex);
            var before = (await rig.Tasks.GetAsync(initial.TaskId, token))!;
            var views = new[] { "goal", "plan", "checkpoints", "action-log", "assumptions", "outputs" };
            Assert.True(OverviewControl(root, "space-task-goal-view").IsVisible);
            Assert.False(OverviewControl(root, "space-task-details").IsVisible);
            var canPause = HeaderButton(root, "space-task-pause").IsEffectivelyEnabled;
            foreach (var selected in views.Concat(new[] { "goal" }))
            {
                var tab = HeaderButton(root, "space-task-tab-" + selected);
                Assert.True(tab.IsEffectivelyEnabled);
                tab.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, tab));
                await loader.WhenActionsIdleAsync().WaitAsync(TimeSpan.FromSeconds(10), token);
                PumpHeader(window);
                foreach (var view in views)
                    Assert.Equal(view == selected, OverviewControl(root, "space-task-" + view + "-view").IsVisible);
                Assert.Same(composer, widget.OriginalComposer);
                Assert.Contains(AuthoredCuiControls.Enumerate(root), control => ReferenceEquals(control, composer));
                Assert.Same(input, Assert.Single(AuthoredCuiControls.Enumerate(root).OfType<TextBox>(),
                    control => AutomationProperties.GetAutomationId(control) == "composer-input"));
                Assert.Equal("Keep this unsent correction", composer.Source.Draft);
                Assert.Equal(selection, (composer.Input.SelectionStart, composer.Input.SelectionLength, composer.Input.CaretIndex));
                Assert.Equal(canPause, HeaderButton(root, "space-task-pause").IsEffectivelyEnabled);
                Assert.True(HeaderButton(root, "task-permission-review-trigger").IsEffectivelyEnabled);
            }

            var details = HeaderButton(root, "space-task-details-toggle");
            details.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, details));
            await loader.WhenActionsIdleAsync().WaitAsync(TimeSpan.FromSeconds(10), token);
            PumpHeader(window);
            Assert.True(OverviewControl(root, "space-task-details").IsVisible);
            Assert.Contains(AuthoredCuiControls.Enumerate(OverviewControl(root, "space-task-details")).OfType<TextBlock>(),
                text => text.Text?.Contains(initial.ExecutionId.ToString("D"), StringComparison.Ordinal) == true);
            details.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, details));
            await loader.WhenActionsIdleAsync().WaitAsync(TimeSpan.FromSeconds(10), token);
            PumpHeader(window);
            Assert.False(OverviewControl(root, "space-task-details").IsVisible);
            Assert.True(OverviewControl(root, "space-task-goal-view").IsVisible);
            Assert.Equal("Keep this unsent correction", composer.Source.Draft);
            Assert.Equal(selection, (composer.Input.SelectionStart, composer.Input.SelectionLength, composer.Input.CaretIndex));
            var after = (await rig.Tasks.GetAsync(initial.TaskId, token))!;
            Assert.Equal(before.PersistenceRevision, after.PersistenceRevision);
            Assert.Equal(before.TaskId, after.TaskId); Assert.Equal(before.ExecutionId, after.ExecutionId);
            Assert.Equal(before.ContextId, after.ContextId);
            Assert.Equal(before.Queue.Select(item => item.Summary), after.Queue.Select(item => item.Summary));
            Assert.Equal(recordedQueue, Assert.Single(after.Queue));
            Assert.Equal(0, rig.Client.Dispatches);
            Assert.Single(rig.Conversations.Messages, message => message.Role == MessageRole.User);
        }
        finally
        {
            await loader.WhenActionsIdleAsync();
            widget.RequestRetirement(); await widget.CloseAndDrainAsync();
            window.Content = null; window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Recorded_task_overview_does_not_claim_live_work_or_owner_acceptance_and_plan_rows_follow_the_actual_source()
    {
        var token = TestContext.Current.CancellationToken;
        await using var rig = new Rig(temporary: false);
        // The canonical telemetry entry records a task without admitting a provider owner.
        var task = await rig.Tasks.BeginAsync(rig.Conversation.Id, Guid.NewGuid(), "Retained task objective",
            TaskExecutionDurability.PersistedPlan, [], token);
        var completedAction = Guid.NewGuid(); var nextAction = Guid.NewGuid();
        await rig.Tasks.RegisterActionAsync(task.TaskId, completedAction, null, "Recorded completed action",
            TaskActionInterruptionPolicy.ReadOnlyCancellable, null, [], token);
        await rig.Tasks.CompleteActionAsync(task.TaskId, completedAction, true, token);
        await rig.Tasks.RegisterActionAsync(task.TaskId, nextAction, completedAction, "Recorded next action",
            TaskActionInterruptionPolicy.ReadOnlyCancellable, null, [], token);
        var widget = await CreateHeaderWidgetAsync(rig);
        using var loader = CreateHeaderLoader();
        var root = LoadHeaderDocument(loader, widget);
        var window = new Window { Width = 700, Height = 900, Content = root };
        try
        {
            window.Show(); PumpHeader(window);
            Assert.Equal("Saved: running", HeaderState(root));
            Assert.True(widget.TryGetValue("ProgressSummary", out var progress));
            Assert.Equal("1 completed · 1 remaining", progress);
            Assert.True(widget.TryGetValue("AcceptanceSummary", out var acceptance));
            Assert.Equal("0 completed actions with recorded owner acceptance.", acceptance);
            Assert.True(widget.TryGetValue("PlanRows", out var firstRows));
            Assert.True(widget.TryGetValue("PlanRows", out var cachedRows));
            Assert.Same(firstRows, cachedRows);
            var rows = Assert.IsAssignableFrom<IReadOnlyList<IReadOnlyDictionary<string, object?>>>(firstRows);
            Assert.Equal(2, rows.Count);
            Assert.Equal("Completed", rows[0]["State"]);
            Assert.Equal("Recorded: running", rows[1]["State"]);
            Assert.Equal("Parent action: " + completedAction.ToString("D"), rows[1]["Parent"]);
            Assert.Equal("No owner acceptance is recorded for this action.", rows[0]["Evidence"]);

            var plan = HeaderButton(root, "space-task-tab-plan");
            plan.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, plan));
            await loader.WhenActionsIdleAsync().WaitAsync(TimeSpan.FromSeconds(10), token);
            PumpHeader(window);
            var steps = OverviewControl(root, "space-task-plan-steps");
            var retainedTitle = Assert.Single(AuthoredCuiControls.Enumerate(steps).OfType<TextBlock>(),
                text => text.Text == "Recorded next action");
            Assert.Contains(AuthoredCuiControls.Enumerate(steps).OfType<TextBlock>(), text => text.Text == "Recorded: running");

            await rig.Tasks.CompleteActionAsync(task.TaskId, nextAction, false, token);
            await widget.DispatchAsync("task.refresh", null, token);
            PumpHeader(window);
            Assert.Equal("Saved: running", HeaderState(root)); // A failed action is not a failed overall task.
            Assert.Same(retainedTitle, Assert.Single(AuthoredCuiControls.Enumerate(steps).OfType<TextBlock>(),
                text => text.Text == "Recorded next action"));
            Assert.Contains(AuthoredCuiControls.Enumerate(steps).OfType<TextBlock>(), text => text.Text == "Failed");
            Assert.DoesNotContain(AuthoredCuiControls.Enumerate(steps).OfType<TextBlock>(), text => text.Text == "Recorded: running");
            Assert.True(widget.TryGetValue("PlanRows", out var updatedRows));
            Assert.NotSame(firstRows, updatedRows);
            Assert.Equal(0, rig.Client.Dispatches);
            Assert.Empty(rig.Conversations.Messages);
        }
        finally
        {
            await loader.WhenActionsIdleAsync();
            widget.RequestRetirement(); await widget.CloseAndDrainAsync();
            window.Content = null; window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Task_permission_review_joins_held_metadata_after_stop_and_preserves_original_faults(bool failOriginalRead)
    {
        var token = TestContext.Current.CancellationToken;
        var rig = new Rig(temporary: false);
        SpaceTaskWidgetPage? widget = null;
        RemediationRequest? originalRequest = null;
        var held = new TaskCompletionSource<RemediationRequest?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var exact = new IOException("controlled original permission metadata failure");
        var injected = false;
        try
        {
            await rig.RunAsync(tools: false);
            var task = rig.Service.CurrentCanonicalTask!;
            var request = Assert.Single(rig.Stream, item => item.Kind == ChatStreamEventKind.PermissionRequired).PermissionRequest!;
            widget = await CreateHeaderWidgetAsync(rig);
            var expected = new ProviderExecutionContext(task.TaskId, task.ContextId, task.ExecutionId,
                task.Attempts.LastOrDefault()?.Id, task.PersistenceRevision);
            originalRequest = rig.RemediationRows.Rows[request.Id];
            rig.RemediationRows.OriginalRead = held.Task;
            var review = rig.Owner.ReviewOriginalAsync(request.Id, token, expected);
            await rig.RemediationRows.OriginalReadEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            // This actual review already owns held.Task. Later Stop preflight reads
            // must observe the real stored request independently, not join this gate.
            rig.RemediationRows.OriginalRead = null;
            Assert.False(review.IsCompleted);

            // Stop the real task while this independently acquired owner read is held.
            // Completing the read must not turn that recorded Stop into a failed owner.
            await widget.DispatchAsync("task.stop", null, token).AsTask().WaitAsync(TimeSpan.FromSeconds(10), token);
            var stopped = (await rig.Tasks.GetAsync(task.TaskId, token))!;
            Assert.Equal(TaskExecutionLifecycle.Cancelled, stopped.State);
            Assert.Equal(task.TaskId, stopped.TaskId); Assert.Equal(task.ExecutionId, stopped.ExecutionId);
            Assert.Equal(TaskRunOriginalRunControlKind.Stop, widget.AcknowledgedOriginalRunControl!.Kind);
            Assert.False(review.IsCompleted);
            if (failOriginalRead)
            {
                held.SetException(exact); injected = true;
                var failure = await Record.ExceptionAsync(() => review.WaitAsync(TimeSpan.FromSeconds(10), token));
                Assert.NotNull(failure);
                Assert.All(Leaves(failure!), cause => Assert.Same(exact, cause));
            }
            else
            {
                held.SetResult(originalRequest);
                Assert.Null(await review.WaitAsync(TimeSpan.FromSeconds(10), token));
                Assert.Null(await rig.Tasks.ReadOriginalTaskPermissionReviewAsync(task.TaskId, task.ExecutionId, token));
                Assert.True(widget.TryGetValue("CanReviewPermission", out var canReview));
                Assert.Equal(false, canReview);
            }
            Assert.Equal(0, rig.Client.Dispatches);
        }
        finally
        {
            rig.RemediationRows.OriginalRead = null;
            held.TrySetResult(originalRequest);
            Exception? pageFailure = null;
            if (widget is not null)
            {
                widget.RequestRetirement();
                pageFailure = await Record.ExceptionAsync(() => widget.CloseAndDrainAsync());
            }
            var ownerFailure = await Record.ExceptionAsync(() => rig.DisposeAsync().AsTask());
            if (injected)
            {
                if (pageFailure is not null) Assert.All(Leaves(pageFailure), cause => Assert.Same(exact, cause));
                Assert.NotNull(ownerFailure);
                Assert.All(Leaves(ownerFailure!), cause => Assert.Same(exact, cause));
            }
            else
            {
                Assert.Null(pageFailure); Assert.Null(ownerFailure);
            }
        }
    }

    [AvaloniaFact]
    public async Task Task_history_selection_revalidates_the_actual_owner_and_rejects_foreign_pages_and_cursors()
    {
        var token = TestContext.Current.CancellationToken;
        await using var rig = new Rig(temporary: false);
        await rig.RunAsync(tools: false);
        var task = rig.Service.CurrentCanonicalTask!;
        var events = new TaskHistoryEvents();
        var source = new SpaceTaskWorkspaceService(new SpaceRegistry(new ObservationSettings()), rig.Conversations, rig.Tasks,
            new ExecutionTraceService(events, events));
        var selected = (await source.ReadTaskAsync(task.TaskId, token)).Selection;
        var writes = rig.Conversations.Writes;
        var first = HistoryEntry(task, "First recorded event", ExecutionActionType.ToolCall);
        var second = HistoryEntry(task, "Earlier recorded event", ExecutionActionType.ToolCall);
        var valid = new TaskExecutionEventPage([new(4, first), new(3, second)], 3);
        events.Read = (_, _, _, _, _, _) => Task.FromResult(valid);
        var page = await source.ReadSelectedTaskEventsAsync(selected, TaskExecutionEventFilter.AllEvents, 2, null, token);
        Assert.Equal(task.TaskId, page.Task.Snapshot.TaskId);
        Assert.Equal(task.ExecutionId, page.Task.Snapshot.ExecutionId);
        Assert.Equal(task.ContextId, page.Task.ContextId);
        Assert.NotNull(page.Next); Assert.True(page.IsLatestPage);
        Assert.Equal(new[] { first.EventId, second.EventId }, page.Rows.Select(row => row.Event.EventId));

        var otherSelection = (await source.ReadTaskAsync(task.TaskId, token)).Selection;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => source.ReadSelectedTaskEventsAsync(otherSelection,
            TaskExecutionEventFilter.AllEvents, 2, page.Next, token));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => source.ReadSelectedTaskEventsAsync(selected,
            TaskExecutionEventFilter.ToolResults, 2, page.Next, token));
        Assert.Single(events.Reads); // A detached cursor cannot even acquire another read.
        events.Read = (_, _, _, _, _, _) => Task.FromResult(new TaskExecutionEventPage(
            [new(4, first with { TaskId = Guid.NewGuid() })], null));
        await Assert.ThrowsAsync<InvalidDataException>(() => source.ReadSelectedTaskEventsAsync(selected,
            TaskExecutionEventFilter.AllEvents, 2, null, token));

        var exactFirst = new IOException("controlled history read failure");
        var exactSecond = new InvalidDataException("controlled history sibling failure");
        var failed = new TaskCompletionSource<TaskExecutionEventPage>(TaskCreationOptions.RunContinuationsAsynchronously);
        failed.SetException([exactFirst, exactSecond]);
        events.Read = (_, _, _, _, _, _) => failed.Task;
        var failure = await Record.ExceptionAsync(() => source.ReadSelectedTaskEventsAsync(selected,
            TaskExecutionEventFilter.AllEvents, 2, null, token));
        Assert.NotNull(failure);
        Assert.Contains(Leaves(failure!), cause => ReferenceEquals(cause, exactFirst));
        Assert.Contains(Leaves(failure!), cause => ReferenceEquals(cause, exactSecond));

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var held = new TaskCompletionSource<TaskExecutionEventPage>(TaskCreationOptions.RunContinuationsAsynchronously);
        events.Read = (_, _, _, _, _, _) => { entered.TrySetResult(); return held.Task; };
        var originalActor = rig.Actors.Current;
        try
        {
            var pending = source.ReadSelectedTaskEventsAsync(selected, TaskExecutionEventFilter.AllEvents, 2, null, token);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            Assert.False(pending.IsCompleted);
            rig.Actors.Current = null;
            held.SetResult(valid);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => pending);
            Assert.True(held.Task.IsCompletedSuccessfully);
        }
        finally { rig.Actors.Current = originalActor; held.TrySetResult(valid); }
        Assert.Equal(task.PersistenceRevision, (await rig.Tasks.GetAsync(task.TaskId, token))!.PersistenceRevision);
        Assert.Equal(writes, rig.Conversations.Writes);
        Assert.Equal(0, rig.Client.Dispatches);
    }

    [AvaloniaFact]
    public async Task Authored_task_history_reads_bounded_saved_pages_without_replacing_the_composer_or_running_work()
    {
        var token = TestContext.Current.CancellationToken;
        await using var rig = new Rig(temporary: false);
        await rig.RunAsync(tools: false);
        var task = rig.Service.CurrentCanonicalTask!;
        var events = new TaskHistoryEvents();
        var result = HistoryEntry(task, "Saved file result", ExecutionActionType.ToolResult, "Recorded output from the original tool");
        var recent = HistoryEntry(task, "Recent recorded action", ExecutionActionType.ToolCall);
        var earlier = HistoryEntry(task, "Earlier recorded action", ExecutionActionType.Planning);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var held = new TaskCompletionSource<TaskExecutionEventPage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var outputEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var outputRead = new TaskCompletionSource<TaskExecutionEventPage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var withdrawnRead = new TaskCompletionSource<TaskExecutionEventPage>(TaskCreationOptions.RunContinuationsAsynchronously);
        events.Read = (_, _, filter, _, before, _) =>
        {
            if (filter == TaskExecutionEventFilter.ToolResults)
            { outputEntered.TrySetResult(); return outputRead.Task; }
            if (before is not null) return Task.FromResult(new TaskExecutionEventPage([new(40, earlier)], null));
            entered.TrySetResult(); return held.Task;
        };
        var widget = await CreateHeaderWidgetAsync(rig, new ExecutionTraceService(events, events));
        var composer = widget.OriginalComposer;
        using var loader = CreateOverviewLoader(widget);
        var root = LoadHeaderDocument(loader, widget);
        var window = new Window { Width = 700, Height = 900, Content = root };
        try
        {
            window.Show(); PumpHeader(window);
            Assert.Empty(events.Reads); // Activation and ordinary source refresh do not load full history.
            composer.Source.Draft = "Keep this unsent instruction";
            composer.Input.SetSelection(5, 6);
            var selection = (composer.Input.SelectionStart, composer.Input.SelectionLength, composer.Input.CaretIndex);
            var input = Assert.Single(AuthoredCuiControls.Enumerate(root).OfType<TextBox>(),
                control => AutomationProperties.GetAutomationId(control) == "composer-input");
            var writes = rig.Conversations.Writes;
            var actionLog = HeaderButton(root, "space-task-tab-action-log");
            actionLog.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, actionLog));
            var action = loader.WhenActionsIdleAsync();
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            Assert.False(action.IsCompleted);
            PumpHeader(window);
            Assert.True(OverviewControl(root, "space-task-action-log-view").IsVisible);
            Assert.False(OverviewControl(root, "space-task-goal-view").IsVisible);
            Assert.Contains(AuthoredCuiControls.Enumerate(OverviewControl(root, "space-task-action-log-view")).OfType<TextBlock>(),
                text => text.Text?.StartsWith("Loading saved action log", StringComparison.Ordinal) == true);
            var plan = HeaderButton(root, "space-task-tab-plan");
            plan.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, plan));
            PumpHeader(window);
            Assert.True(OverviewControl(root, "space-task-plan-view").IsVisible);
            actionLog.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, actionLog));
            PumpHeader(window);
            Assert.True(OverviewControl(root, "space-task-action-log-view").IsVisible);
            Assert.Single(events.Reads); // Re-entry joins the SAME pending read.
            Assert.True(HeaderButton(root, "space-task-pause").IsEffectivelyEnabled);
            Assert.False(HeaderButton(root, "space-task-action-log-earlier").IsEffectivelyEnabled);
            Assert.Same(composer, widget.OriginalComposer);
            held.SetResult(new TaskExecutionEventPage([new(42, recent), new(41, result)], 41));
            await action.WaitAsync(TimeSpan.FromSeconds(10), token);
            await loader.WhenActionsIdleAsync().WaitAsync(TimeSpan.FromSeconds(10), token);
            PumpHeader(window);
            plan.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, plan));
            actionLog.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, actionLog));
            await loader.WhenActionsIdleAsync().WaitAsync(TimeSpan.FromSeconds(10), token);
            PumpHeader(window);
            Assert.Single(events.Reads); // A completed observed page needs no duplicate query.
            Assert.Contains(AuthoredCuiControls.Enumerate(OverviewControl(root, "space-task-action-log-rows")).OfType<TextBlock>(),
                text => text.Text == "Recent recorded action");
            var older = HeaderButton(root, "space-task-action-log-earlier");
            Assert.True(older.IsEffectivelyEnabled);
            older.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, older));
            await loader.WhenActionsIdleAsync().WaitAsync(TimeSpan.FromSeconds(10), token);
            PumpHeader(window);
            Assert.Equal(41L, events.Reads[^1].Before);
            Assert.Contains(AuthoredCuiControls.Enumerate(OverviewControl(root, "space-task-action-log-rows")).OfType<TextBlock>(),
                text => text.Text == "Earlier recorded action");
            Assert.False(older.IsEffectivelyEnabled);
            var outputs = HeaderButton(root, "space-task-tab-outputs");
            outputs.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, outputs));
            var outputAction = loader.WhenActionsIdleAsync();
            await outputEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            Assert.False(outputAction.IsCompleted);
            PumpHeader(window);
            Assert.True(OverviewControl(root, "space-task-outputs-view").IsVisible);
            Assert.False(OverviewControl(root, "space-task-action-log-view").IsVisible);
            Assert.Contains(AuthoredCuiControls.Enumerate(OverviewControl(root, "space-task-outputs-view")).OfType<TextBlock>(),
                text => text.Text?.StartsWith("Loading saved tool results", StringComparison.Ordinal) == true);
            outputRead.SetResult(new TaskExecutionEventPage([new(41, result)], null));
            await outputAction.WaitAsync(TimeSpan.FromSeconds(10), token);
            PumpHeader(window);
            Assert.Equal(TaskExecutionEventFilter.ToolResults, events.Reads[^1].Filter);
            Assert.Equal(20, events.Reads[^1].Maximum);
            Assert.Contains(AuthoredCuiControls.Enumerate(OverviewControl(root, "space-task-outputs-rows")).OfType<TextBlock>(),
                text => text.Text == "Recorded output from the original tool");
            Assert.All(events.Reads, read => { Assert.Equal(task.TaskId, read.Task); Assert.Equal(task.ExecutionId, read.Run); });
            Assert.Same(input, Assert.Single(AuthoredCuiControls.Enumerate(root).OfType<TextBox>(),
                control => AutomationProperties.GetAutomationId(control) == "composer-input"));
            Assert.Equal("Keep this unsent instruction", composer.Source.Draft);
            Assert.Equal(selection, (composer.Input.SelectionStart, composer.Input.SelectionLength, composer.Input.CaretIndex));
            Assert.Equal(task.PersistenceRevision, (await rig.Tasks.GetAsync(task.TaskId, token))!.PersistenceRevision);
            Assert.Equal(writes, rig.Conversations.Writes); Assert.Equal(0, rig.Client.Dispatches);

            var withdrawalEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            events.Read = (_, _, _, _, _, _) => { withdrawalEntered.TrySetResult(); return withdrawnRead.Task; };
            var refresh = HeaderButton(root, "space-task-outputs-refresh");
            refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, refresh));
            var withdrawnAction = loader.WhenActionsIdleAsync();
            await withdrawalEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            Assert.False(withdrawnAction.IsCompleted);
            widget.Deactivate();
            withdrawnRead.SetResult(new TaskExecutionEventPage([new(41, result)], null));
            await withdrawnAction.WaitAsync(TimeSpan.FromSeconds(10), token);
            Assert.True(withdrawnRead.Task.IsCompletedSuccessfully);
            Assert.True(widget.TryGetValue("OutputsRows", out var withdrawnRows));
            Assert.Empty(Assert.IsAssignableFrom<IReadOnlyList<IReadOnlyDictionary<string, object?>>>(withdrawnRows));
        }
        finally
        {
            held.TrySetResult(new TaskExecutionEventPage([], null));
            outputRead.TrySetResult(new TaskExecutionEventPage([], null));
            withdrawnRead.TrySetResult(new TaskExecutionEventPage([], null));
            await loader.WhenActionsIdleAsync();
            widget.RequestRetirement(); await widget.CloseAndDrainAsync();
            window.Content = null; window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Cached_task_history_withholds_rows_until_fresh_authorization_on_reentry_or_reactivation(
        bool reactivate, bool changeMembership)
    {
        var token = TestContext.Current.CancellationToken;
        await using var rig = new Rig(temporary: false);
        await rig.RunAsync(tools: false);
        var task = rig.Service.CurrentCanonicalTask!;
        var recorded = HistoryEntry(task, "Private cached action", ExecutionActionType.ToolResult, "Private saved result");
        var savedOutput = HistoryEntry(task, "Private cached output", ExecutionActionType.ToolResult, "Private saved output");
        var events = new TaskHistoryEvents
        {
            Read = (_, _, filter, _, _, _) => Task.FromResult(new TaskExecutionEventPage(
                [new(1, filter == TaskExecutionEventFilter.ToolResults ? savedOutput : recorded)], null))
        };
        var widget = await CreateHeaderWidgetAsync(rig, new ExecutionTraceService(events, events));
        using var loader = CreateOverviewLoader(widget);
        var root = LoadHeaderDocument(loader, widget);
        var window = new Window { Width = 700, Height = 900, Content = root };
        var originalActor = rig.Actors.Current;
        var originalConversation = rig.Conversations.Current;
        var held = new TaskCompletionSource<TaskExecutionSnapshot?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Exception? exactDenial = null;
        void AssertHistoryWithheld()
        {
            PumpHeader(window);
            foreach (var binding in new[] { "ActionLogRows", "OutputsRows" })
            {
                Assert.True(widget.TryGetValue(binding, out var rows));
                Assert.Empty(Assert.IsAssignableFrom<IReadOnlyList<IReadOnlyDictionary<string, object?>>>(rows));
            }
            Assert.True(widget.TryGetValue("TaskHistoryDetails", out var details));
            var detailText = Assert.IsType<string>(details);
            Assert.DoesNotContain(recorded.EventId.ToString("D"), detailText, StringComparison.Ordinal);
            Assert.DoesNotContain(savedOutput.EventId.ToString("D"), detailText, StringComparison.Ordinal);
            foreach (var binding in new[] { "ActionLogStatus", "OutputsStatus" })
            {
                Assert.True(widget.TryGetValue(binding, out var status));
                Assert.DoesNotContain("1 records", Assert.IsType<string>(status), StringComparison.Ordinal);
            }
            // Empty Repeat items are retired from the authored tree. Inspect all
            // retained nodes rather than require a removed row container to exist.
            Assert.DoesNotContain(AuthoredCuiControls.Enumerate(root).OfType<TextBlock>(),
                text => text.Text is "Private cached action" or "Private saved result" or "Private cached output" or "Private saved output");
        }
        try
        {
            window.Show(); PumpHeader(window);
            var actionLog = HeaderButton(root, "space-task-tab-action-log");
            actionLog.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, actionLog));
            await loader.WhenActionsIdleAsync().WaitAsync(TimeSpan.FromSeconds(10), token);
            PumpHeader(window);
            Assert.Contains(AuthoredCuiControls.Enumerate(OverviewControl(root, "space-task-action-log-rows")).OfType<TextBlock>(),
                text => text.Text == "Private cached action");
            Assert.Single(events.Reads);
            var outputs = HeaderButton(root, "space-task-tab-outputs");
            outputs.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, outputs));
            await loader.WhenActionsIdleAsync().WaitAsync(TimeSpan.FromSeconds(10), token);
            PumpHeader(window);
            Assert.Contains(AuthoredCuiControls.Enumerate(OverviewControl(root, "space-task-outputs-rows")).OfType<TextBlock>(),
                text => text.Text == "Private saved output");
            actionLog.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, actionLog));
            await loader.WhenActionsIdleAsync().WaitAsync(TimeSpan.FromSeconds(10), token);
            PumpHeader(window);
            Assert.Contains(AuthoredCuiControls.Enumerate(OverviewControl(root, "space-task-action-log-rows")).OfType<TextBlock>(),
                text => text.Text == "Private cached action");
            Assert.Equal(2, events.Reads.Count); // Successful re-entry reuses the cached event page.

            if (reactivate) widget.Deactivate();
            else
            {
                var goal = HeaderButton(root, "space-task-tab-goal");
                goal.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, goal));
                await loader.WhenActionsIdleAsync().WaitAsync(TimeSpan.FromSeconds(10), token);
            }
            if (changeMembership)
                rig.Conversations.Current = originalConversation! with { SpaceId = Guid.NewGuid() };
            else
                rig.Actors.Current = null;
            // Missing actor is rejected before the task store is acquired. Membership
            // validation really acquires a task read, so hold that original to inspect
            // the pending presentation without inventing a read after early denial.
            if (changeMembership) rig.TaskRows.OverrideRead = held.Task;
            Task pending;
            if (reactivate) pending = widget.ActivateAsync(token);
            else
            {
                actionLog.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, actionLog));
                pending = loader.WhenActionsIdleAsync();
            }
            if (changeMembership)
            {
                await rig.TaskRows.OverrideReadEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
                Assert.False(pending.IsCompleted);
                AssertHistoryWithheld();
                Assert.Equal(2, events.Reads.Count); // Reauthorization never substitutes another event query.
            }

            rig.TaskRows.OverrideRead = null;
            held.TrySetResult(task);
            var failure = await Record.ExceptionAsync(() => pending.WaitAsync(TimeSpan.FromSeconds(10), token));
            Assert.NotNull(failure);
            exactDenial = Leaves(failure!).First();
            if (changeMembership) Assert.IsType<InvalidOperationException>(exactDenial);
            else Assert.IsType<UnauthorizedAccessException>(exactDenial);
            Assert.All(Leaves(failure!), cause => Assert.Same(exactDenial, cause));
            AssertHistoryWithheld();
            Assert.Equal(2, events.Reads.Count);
            Assert.Equal(0, rig.Client.Dispatches);
        }
        finally
        {
            rig.Actors.Current = originalActor; rig.Conversations.Current = originalConversation;
            rig.TaskRows.OverrideRead = null; held.TrySetResult(task);
            var actionFailure = await Record.ExceptionAsync(() => loader.WhenActionsIdleAsync());
            widget.RequestRetirement();
            var closeFailure = await Record.ExceptionAsync(() => widget.CloseAndDrainAsync());
            if (exactDenial is not null)
            {
                if (actionFailure is not null) Assert.All(Leaves(actionFailure), cause => Assert.Same(exactDenial, cause));
                Assert.NotNull(closeFailure);
                Assert.All(Leaves(closeFailure!), cause => Assert.Same(exactDenial, cause));
            }
            else
            {
                Assert.Null(actionFailure); Assert.Null(closeFailure);
            }
            window.Content = null; window.Close();
        }
    }

    private static async Task<QueuedFollowUpTask> RecordPriorQueuedFollowUpAsync(Rig rig,
        TaskExecutionSnapshot snapshot, string summary, CancellationToken token)
    {
        // Explicit legacy fixture history, without executable queued input. Reopening
        // preserves the row; the actual canonical queue owner's Stop preserves its
        // identity/content while marking it Cancelled before child admission. This
        // does not submit a new Queue command or reconstruct missing input.
        Assert.Empty(snapshot.Queue);
        var recorded = new QueuedFollowUpTask(Guid.NewGuid(), snapshot.TaskId, snapshot.ExecutionId, summary,
            1, 0, QueuedFollowUpState.Queued, null, snapshot.UpdatedAt, snapshot.UpdatedAt) { Input = null };
        var expectedRevision = checked(snapshot.PersistenceRevision + 1);
        await rig.TaskRows.UpsertAsync(snapshot with { Queue = [recorded], PersistenceRevision = expectedRevision }, token);
        var persisted = Assert.IsType<TaskExecutionSnapshot>(await rig.Tasks.GetAsync(snapshot.TaskId, token));
        Assert.Equal(expectedRevision, persisted.PersistenceRevision);
        Assert.Equal(snapshot.TaskId, persisted.TaskId); Assert.Equal(snapshot.ExecutionId, persisted.ExecutionId);
        Assert.Equal(recorded, Assert.Single(persisted.Queue));
        return recorded;
    }

    private static ExecutionEvent HistoryEntry(TaskExecutionSnapshot task, string name, ExecutionActionType kind, string? detail = null) =>
        new(Guid.NewGuid(), task.ExecutionId, Guid.NewGuid(), null, ExecutionOrigin.Haven, kind,
            ExecutionActionStatus.Completed, name, null, detail, "recorded-tool", DateTimeOffset.UnixEpoch, TaskId: task.TaskId);

    private sealed class TaskHistoryEvents : IExecutionEventRepository, ITaskExecutionEventReader, IActionFeedbackRepository
    {
        internal readonly List<(Guid Task, Guid Run, TaskExecutionEventFilter Filter, int Maximum, long? Before)> Reads = [];
        internal Func<Guid, Guid, TaskExecutionEventFilter, int, long?, CancellationToken, Task<TaskExecutionEventPage>> Read =
            (_, _, _, _, _, _) => throw new InvalidOperationException("Configure the actual controlled event read.");
        public Task<TaskExecutionEventPage> ReadTaskEventsAsync(Guid task, Guid run, TaskExecutionEventFilter filter,
            int maximum, long? before, CancellationToken token)
        { Reads.Add((task, run, filter, maximum, before)); return Read(task, run, filter, maximum, before, token); }
        public Task AppendAsync(IReadOnlyList<ExecutionEvent> values, CancellationToken token) => throw new NotSupportedException();
        public Task<IReadOnlyList<ExecutionEvent>> GetExecutionAsync(Guid run, CancellationToken token) => throw new NotSupportedException();
        public Task<IReadOnlyList<ExecutionSummary>> SearchExecutionsAsync(string? query, int limit, CancellationToken token) => throw new NotSupportedException();
        public Task UpsertAsync(ActionFeedback value, CancellationToken token) => throw new NotSupportedException();
        public Task<ActionFeedback?> GetAsync(Guid run, Guid action, CancellationToken token) => throw new NotSupportedException();
        public Task DeleteAsync(Guid id, CancellationToken token) => throw new NotSupportedException();
    }

    private static Control OverviewControl(Control root, string id) => AuthoredCuiControls.Enumerate(root)
        .Single(control => AutomationProperties.GetAutomationId(control) == id);

    private static CuiControlLoader CreateOverviewLoader(SpaceTaskWidgetPage widget)
    {
        var controls = new CuiControlRegistry();
        controls.RegisterImageSourceResolver(HavenPackagedSvgResolver.Resolve);
        controls.BindAuthoredControl("task-composer-mount", _ => widget.OriginalComposer);
        return new CuiControlLoader(controls);
    }

    private static async Task<SpaceTaskWidgetPage> CreateHeaderWidgetAsync(Rig rig, ExecutionTraceService? traces = null)
    {
        var token = TestContext.Current.CancellationToken;
        var task = rig.Service.CurrentCanonicalTask ?? await rig.Tasks.GetByContextAsync(rig.Conversation.Id, token)
            ?? throw new InvalidOperationException("The test must first record its actual task.");
        var spaces = new SpaceRegistry(new ObservationSettings());
        var source = new SpaceTaskWorkspaceService(spaces, rig.Conversations, rig.Tasks, traces);
        SpaceTaskWidgetPage widget;
        if (task.OwnerBinding is not null)
        {
            // Use the real All Tasks selection. Moving an already accepted conversation
            // into a different Space/kind would invalidate its exact continuation input.
            var observed = await source.ReadTaskAsync(task.TaskId, token);
            widget = new SpaceTaskWidgetPage(source, rig.Tasks, observed.Selection, new PermissionReviewUnavailableReadiness());
        }
        else
        {
            // A telemetry-only fixture has no issued task owner. Its existing conversation
            // is read through the ordinary Space path; this grants no provider continuation.
            var space = await spaces.CreateAsync("Recorded task overview", cancellationToken: token);
            rig.Conversations.Current = rig.Conversation with
            {
                Mode = HavenMode.Tasks, Kind = ConversationKind.Task, SpaceId = space.Id, IsTemporary = false
            };
            widget = new SpaceTaskWidgetPage(source, rig.Tasks, space.Id, rig.Conversation.Id,
                new PermissionReviewUnavailableReadiness(), expectedOriginalTaskId: task.TaskId, expectedOriginalExecutionId: task.ExecutionId);
        }
        await widget.ActivateAsync(token);
        return widget;
    }

    // Load the actual authored document against its actual widget command owner.
    // This is source/control verification; the readiness probe above grants no native readiness.
    private static CuiControlLoader CreateHeaderLoader()
    {
        var controls = new CuiControlRegistry();
        controls.RegisterImageSourceResolver(HavenPackagedSvgResolver.Resolve);
        return new CuiControlLoader(controls);
    }

    private static Control LoadHeaderDocument(CuiControlLoader loader, SpaceTaskWidgetPage widget)
    {
        loader.SetBindingContext(widget); loader.SetActionDispatcher(widget);
        var root = Assert.IsAssignableFrom<Control>(loader.Load(widget.Document));
        loader.WireBindings(root);
        return root;
    }

    private static Button HeaderButton(Control root, string id) => AuthoredCuiControls.Enumerate(root).OfType<Button>()
        .Single(button => AutomationProperties.GetAutomationId(button) == id);

    private static string? HeaderState(Control root) => AuthoredCuiControls.Enumerate(root).OfType<TextBlock>()
        .Single(text => AutomationProperties.GetAutomationId(text) == "space-task-state").Text;

    private static void PumpHeader(Window window) { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); }
}
