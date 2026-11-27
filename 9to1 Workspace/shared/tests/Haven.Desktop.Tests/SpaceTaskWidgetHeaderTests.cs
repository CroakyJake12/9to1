using System.ComponentModel;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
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
        await rig.Tasks.SubmitFollowUpAsync(initial.TaskId, "retained queued instruction", TaskFollowUpMode.Queue, null, null, token);
        var widget = await CreateHeaderWidgetAsync(rig);
        using var loader = CreateHeaderLoader();
        var root = LoadHeaderDocument(loader, widget);
        var window = new Window { Width = 420, Height = 720, Content = root };
        try
        {
            window.Show(); PumpHeader(window);
            widget.OriginalComposer.Source.Draft = "Keep this unsent correction";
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
            Assert.Contains(stopped.Queue, item => item.Summary == "retained queued instruction");
            Assert.Equal("Keep this unsent correction", widget.OriginalComposer.Source.Draft);
            Assert.Equal("Stopped", HeaderState(root));
            Assert.False(stop.IsEffectivelyEnabled);
            Assert.False(HeaderButton(root, "space-task-resume").IsVisible);
            Assert.False(HeaderButton(root, "space-task-pause").IsVisible);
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

    private static async Task<SpaceTaskWidgetPage> CreateHeaderWidgetAsync(Rig rig)
    {
        var token = TestContext.Current.CancellationToken;
        var task = rig.Service.CurrentCanonicalTask!;
        var spaces = new SpaceRegistry(new ObservationSettings());
        var space = await spaces.CreateAsync("Task header controls", cancellationToken: token);
        var conversation = rig.Conversation with
        {
            Mode = HavenMode.Tasks, Kind = ConversationKind.Task, SpaceId = space.Id, IsTemporary = false
        };
        rig.Conversations.Current = conversation;
        var source = new SpaceTaskWorkspaceService(spaces, rig.Conversations, rig.Tasks);
        var widget = new SpaceTaskWidgetPage(source, rig.Tasks, space.Id, conversation.Id,
            new PermissionReviewUnavailableReadiness(), expectedOriginalTaskId: task.TaskId, expectedOriginalExecutionId: task.ExecutionId);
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
        var loaded = loader.Load(widget.Document);
        Assert.Empty(loaded.Diagnostics);
        var root = Assert.IsAssignableFrom<Control>(loaded.Root);
        loader.WireBindings(root);
        return root;
    }

    private static Button HeaderButton(Control root, string id) => AuthoredCuiControls.Enumerate(root).OfType<Button>()
        .Single(button => AutomationProperties.GetAutomationId(button) == id);

    private static string? HeaderState(Control root) => AuthoredCuiControls.Enumerate(root).OfType<TextBlock>()
        .Single(text => AutomationProperties.GetAutomationId(text) == "space-task-state").Text;

    private static void PumpHeader(Window window) { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); }
}
