using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.VisualTree;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Haven.Desktop.Views.Pages.Chat;
using Xunit;

namespace Haven.Desktop.Tests;

public sealed class ChatConversationTaskHeaderTests
{
    [Fact]
    public async Task Header_refuses_stale_task_lease_conversation_and_command_availability()
    {
        var source = new TaskSource();
        var context = new object();
        var bindings = new ChatConversationHeaderBindings { IsCurrentContext = value => ReferenceEquals(value, context) };
        bindings.UpdateConversation(context, "Actual task", "Selected model");
        bindings.BindTaskControls(source, () => source.Applicable);
        Assert.True(bindings.TryGetValue("Header.TaskTarget", out var staleLease));
        source.ActionIdentity = new object();
        await bindings.DispatchAsync("chat.header.task-stop", staleLease, TestContext.Current.CancellationToken);
        Assert.Equal(0, source.StopCalls);
        Assert.True(bindings.TryGetValue("Header.TaskTarget", out var staleConversation));
        context = new object();
        bindings.UpdateConversation(context, "Another task", "Selected model");
        await bindings.DispatchAsync("chat.header.task-stop", staleConversation, TestContext.Current.CancellationToken);
        Assert.Equal(0, source.StopCalls);
        Assert.True(bindings.TryGetValue("Header.TaskTarget", out var unavailable));
        source.CanStop = false; // Live authority changed without a presentation notification.
        await bindings.DispatchAsync("chat.header.task-stop", unavailable, TestContext.Current.CancellationToken);
        Assert.Equal(0, source.StopCalls);
        Assert.Equal("Keep this exact draft.", source.Draft);
    }

    [Fact]
    public async Task Refresh_retains_the_same_issued_target_and_stop_uses_the_actual_stop_owner()
    {
        var source = new TaskSource();
        var bindings = new ChatConversationHeaderBindings();
        bindings.BindTaskControls(source, () => source.Applicable);
        Assert.True(bindings.TryGetValue("Header.TaskTarget", out var target));
        var notifications = 0;
        bindings.PropertyChanged += (_, _) => notifications++;
        for (var index = 0; index < 20; index++) bindings.RefreshTaskControls();
        Assert.Equal(0, notifications);
        Assert.True(bindings.TryGetValue("Header.TaskTarget", out var retained));
        Assert.Same(target, retained);
        await bindings.DispatchAsync("chat.header.task-stop", target, TestContext.Current.CancellationToken);
        Assert.Equal(1, source.StopCalls);
        Assert.Equal(0, source.PauseCalls);
        Assert.Equal("Keep this exact draft.", source.Draft);
    }

    [Fact]
    public async Task Presentation_failure_cannot_abandon_the_acquired_pause_or_hide_its_failure()
    {
        var source = new TaskSource();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        source.PauseOperation = () => new ValueTask(release.Task);
        var bindings = new ChatConversationHeaderBindings();
        bindings.BindTaskControls(source, () => source.Applicable);
        Assert.True(bindings.TryGetValue("Header.TaskTarget", out var target));
        var presentationFailure = new IOException("Actual header publication failed.");
        var ownerFailure = new IOException("Actual pause failed.");
        PropertyChangedEventHandler listener = (_, _) => throw presentationFailure;
        bindings.PropertyChanged += listener;
        var pausing = bindings.DispatchAsync("chat.header.task-pause", target, TestContext.Current.CancellationToken).AsTask();
        try
        {
            Assert.Equal(1, source.PauseCalls);
            Assert.False(pausing.IsCompleted);
            release.SetException(ownerFailure);
            var failure = await Assert.ThrowsAnyAsync<Exception>(() => pausing);
            Assert.True(Contains(failure, presentationFailure));
            Assert.True(Contains(failure, ownerFailure));
        }
        finally
        {
            bindings.PropertyChanged -= listener;
            release.TrySetResult();
            _ = await Record.ExceptionAsync(() => pausing);
        }
    }

    [AvaloniaFact]
    public async Task Authored_pause_remains_pending_until_its_owner_ack_and_header_close_joins_it()
    {
        var source = new TaskSource();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        source.PauseOperation = () => new ValueTask(release.Task);
        var bindings = new ChatConversationHeaderBindings();
        bindings.BindTaskControls(source, () => source.Applicable);
        var view = new ChatConversationHeaderCuiView(bindings);
        var window = new Window { Width = 780, Height = 300, Content = view };
        try
        {
            window.Show();
            await view.InitializeAsync();
            await ChatConversationPresentationTests.PumpAsync(window);
            var pause = ChatConversationPresentationTests.Find<Button>(view, "chat-conversation-task-pause");
            Assert.True(pause.IsEffectivelyVisible);
            Assert.True(pause.IsEffectivelyEnabled);
            Assert.Equal("Pause", AutomationProperties.GetName(pause));
            Assert.NotNull(Assert.Single(pause.GetVisualDescendants().OfType<Image>()).Source);
            pause.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var settlement = view.CaptureOriginalActionSettlement();
            Assert.Equal(1, source.PauseCalls);
            Assert.False(settlement.IsCompleted);
            Assert.False(pause.IsEffectivelyEnabled);
            Assert.Equal("Pausing…", AutomationProperties.GetName(pause));
            var stop = ChatConversationPresentationTests.Find<Button>(view, "chat-conversation-task-stop");
            Assert.True(stop.IsEffectivelyEnabled); // A held Pause never conceals the live Stop authority.
            var close = view.CloseAsync();
            Assert.False(close.IsCompleted);
            release.SetResult();
            await settlement.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            await close.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.Same(close, view.CloseAsync());
            Assert.Equal("Keep this exact draft.", source.Draft);
        }
        finally
        {
            release.TrySetResult();
            await view.CloseAsync();
            window.Content = null; window.Close();
        }
    }

    private static bool Contains(Exception actual, Exception expected) => ReferenceEquals(actual, expected) ||
        actual is AggregateException aggregate && aggregate.InnerExceptions.Any(item => Contains(item, expected)) ||
        actual.InnerException is { } inner && Contains(inner, expected);

    private sealed class TaskSource : IChatComposerSource
    {
        public object? ActionIdentity { get; set; } = new object();
        public bool Applicable { get; set; } = true;
        public bool CanPause => true;
        public bool CanStop { get; set; } = true;
        public int StopCalls, PauseCalls;
        public Func<ValueTask>? PauseOperation;
        public string Draft { get; set; } = "Keep this exact draft.";
        public string Placeholder => "Message";
        public bool IsSending => true;
        public bool IsSafetyLocked => false;
        public bool HasAdd => true;
        public bool CanSend => true;
        public bool IsEditing => false;
        public IReadOnlyList<ChatComposerChip> Chips => [];
        public ValueTask Pause() { PauseCalls++; return PauseOperation?.Invoke() ?? ValueTask.CompletedTask; }
        public ValueTask Stop() { StopCalls++; return ValueTask.CompletedTask; }
        public ValueTask Send() => ValueTask.CompletedTask;
        public ValueTask Add() => ValueTask.CompletedTask;
        public ValueTask OpenSettings() => ValueTask.CompletedTask;
        public ValueTask CloseSettings() => ValueTask.CompletedTask;
        public ValueTask SetActionMode(string mode) => ValueTask.CompletedTask;
        public ValueTask SetResponseMode(string mode) => ValueTask.CompletedTask;
        public ValueTask InvokeChip(string id) => ValueTask.CompletedTask;
        public ValueTask RemoveChip(string id) => ValueTask.CompletedTask;
        public ValueTask FormatSelection(string command) => ValueTask.CompletedTask;
        public ValueTask InsertEmoji(string emoji) => ValueTask.CompletedTask;
        public ValueTask CancelEdit() => ValueTask.CompletedTask;
    }
}
