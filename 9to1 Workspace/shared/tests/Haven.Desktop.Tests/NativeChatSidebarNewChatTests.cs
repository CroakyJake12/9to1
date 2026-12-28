using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.HavenUI.Backend;
using Haven.Desktop.Views.Shell.NativePresentation;
using Haven.UI;

namespace Haven.Desktop.Tests;

public sealed class NativeChatSidebarNewChatTests
{
    [AvaloniaFact]
    public async Task Rapid_new_chat_activation_starts_only_one_conversation_until_creation_finishes()
    {
        var firstStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var startCount = 0;

        using var sidebar = new NativeChatSidebar(
            new EmptyConversationRepository(),
            new EmptyContainerRepository(),
            _ => Task.CompletedTask,
            async (_, _) =>
            {
                var count = Interlocked.Increment(ref startCount);
                if (count == 1)
                {
                    firstStarted.TrySetResult(true);
                    await releaseFirst.Task;
                }
            },
            _ => Task.CompletedTask);

        var window = new Window { Width = 420, Height = 700, Content = sidebar };
        try
        {
            window.Show();
            window.UpdateLayout();
            var router = new HavenInputRouter(sidebar.Scene.Root);
            var button = sidebar.Scene.NewChat;
            var point = new HavenPoint(button.Bounds.X + button.Bounds.Width / 2, button.Bounds.Y + button.Bounds.Height / 2);

            router.PointerPressed(point);
            Assert.True(router.PointerReleased(point));
            await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.False(button.GetValue(HavenProperties.Enabled));

            router.PointerPressed(point);
            router.PointerReleased(point);
            await Task.Delay(50);
            Assert.Equal(1, Volatile.Read(ref startCount));

            releaseFirst.TrySetResult(true);
            await WaitUntilAsync(() => button.GetValue(HavenProperties.Enabled));

            router.PointerPressed(point);
            Assert.True(router.PointerReleased(point));
            await WaitUntilAsync(() => Volatile.Read(ref startCount) == 2);
            Assert.Equal(2, Volatile.Read(ref startCount));
        }
        finally
        {
            releaseFirst.TrySetResult(true);
            window.Content = null;
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Mode_switch_discards_late_history_and_joined_refresh_waits_for_current_mode()
    {
        var repo = new DelayedConversationRepository();
        var store = new NativeChatUiStateStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "sidebar.json"));
        using var sidebar = new NativeChatSidebar(repo, new EmptyContainerRepository(),
            _ => Task.CompletedTask, (_, _) => Task.CompletedTask, _ => Task.CompletedTask, store);
        await repo.ChatStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        sidebar.SetMode(HavenMode.Study);
        var joined = sidebar.RefreshAsync();
        Assert.False(joined.IsCompleted);
        repo.ChatResult.TrySetResult([MakeConversation(HavenMode.Chat, "Old Chat")]);
        await repo.StudyStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(sidebar.Scene.PinnedRows.Items);
        Assert.False(joined.IsCompleted);
        repo.StudyResult.TrySetResult([MakeConversation(HavenMode.Study, "Current Study")]);
        await joined.WaitAsync(TimeSpan.FromSeconds(5));
        var row = Assert.Single(sidebar.Scene.PinnedRows.Items);
        Assert.StartsWith("Current Study", row.GetComponent<Haven.UI.Components.Button>("Open").Content);
    }

    [AvaloniaFact]
    public async Task Row_more_button_opens_the_manage_popup_at_its_own_bounds()
    {
        var repo = new RegionConversationRepository();
        repo.Result.TrySetResult([MakeConversation(HavenMode.Chat, "Probe Chat")]);
        using var sidebar = new NativeChatSidebar(repo, new EmptyContainerRepository(),
            _ => Task.CompletedTask, (_, _) => Task.CompletedTask, _ => Task.CompletedTask);
        var window = new Window { Width = 420, Height = 700, Content = sidebar };
        try
        {
            window.Show();
            window.UpdateLayout();
            for (var attempt = 0; attempt < 500 && sidebar.Scene.PinnedRows.Items.Count == 0 && sidebar.Scene.ChatRows.Items.Count == 0; attempt++)
                await Task.Delay(10);
            window.UpdateLayout();
            var item = (sidebar.Scene.PinnedRows.Items.Count > 0 ? sidebar.Scene.PinnedRows.Items : sidebar.Scene.ChatRows.Items).First();
            var more = item.GetComponent<Haven.UI.Components.Button>("More");
            var open = item.GetComponent<Haven.UI.Components.Button>("Open");
            Assert.True(more.Bounds.Width > 0 && more.Bounds.Height > 0,
                $"More bounds {more.Bounds.X},{more.Bounds.Y} {more.Bounds.Width}x{more.Bounds.Height}; Open bounds {open.Bounds.X},{open.Bounds.Y} {open.Bounds.Width}x{open.Bounds.Height}");
            var router = new HavenInputRouter(sidebar.Scene.Root);
            var point = new HavenPoint(more.Bounds.X + more.Bounds.Width / 2, more.Bounds.Y + more.Bounds.Height / 2);
            router.PointerPressed(point);
            Assert.True(router.PointerReleased(point));
            await Task.Delay(200);
            Assert.True(sidebar.Scene.Root.Children.OfType<Haven.UI.Components.PopupMenu>().Any(),
                $"No popup after clicking More center {point}; More bounds {more.Bounds.X},{more.Bounds.Y} {more.Bounds.Width}x{more.Bounds.Height}; Open bounds {open.Bounds.X},{open.Bounds.Y} {open.Bounds.Width}x{open.Bounds.Height}");
        }
        finally
        {
            window.Content = null;
            window.Close();
        }
    }

    private sealed class RegionConversationRepository : EmptyConversationRepository
    {
        internal readonly TaskCompletionSource<IReadOnlyList<Conversation>> Result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override Task<IReadOnlyList<Conversation>> GetRecentAsync(HavenMode? mode, int limit, CancellationToken cancellationToken) => Result.Task;
    }

    private static Conversation MakeConversation(HavenMode mode, string title) =>
        new(Guid.NewGuid(), mode, mode == HavenMode.Chat ? ConversationKind.Chat : ConversationKind.QuickChat,
            title, null, null, true, false, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);

    private sealed class DelayedConversationRepository : EmptyConversationRepository
    {
        internal readonly TaskCompletionSource<bool> ChatStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource<bool> StudyStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource<IReadOnlyList<Conversation>> ChatResult = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource<IReadOnlyList<Conversation>> StudyResult = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override Task<IReadOnlyList<Conversation>> GetRecentAsync(HavenMode? mode, int limit, CancellationToken cancellationToken)
        {
            if (mode == HavenMode.Chat)
            {
                ChatStarted.TrySetResult(true);
                return ChatResult.Task.WaitAsync(cancellationToken);
            }
            StudyStarted.TrySetResult(true);
            return StudyResult.Task.WaitAsync(cancellationToken);
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            if (condition()) return;
            await Task.Delay(10);
        }

        Assert.True(condition());
    }

    [AvaloniaFact]
    public async Task Deferred_sidebar_construction_does_not_query_conversations_until_reloaded()
    {
        var repo = new CountingConversationRepository();
        using var sidebar = new NativeChatSidebar(
            repo,
            new EmptyContainerRepository(),
            _ => Task.CompletedTask,
            (_, _) => Task.CompletedTask,
            _ => Task.CompletedTask,
            loadOnConstruct: false);

        await Task.Delay(50);
        Assert.Equal(0, repo.GetRecentCalls);

        await sidebar.ReloadSpaceScopeAsync();
        Assert.Equal(1, repo.GetRecentCalls);
    }

    [AvaloniaFact]
    public async Task Database_failure_during_refresh_surfaces_status_without_faulting_task()
    {
        var repo = new FailingDbConversationRepository();
        using var sidebar = new NativeChatSidebar(
            repo,
            new EmptyContainerRepository(),
            _ => Task.CompletedTask,
            (_, _) => Task.CompletedTask,
            _ => Task.CompletedTask,
            loadOnConstruct: false);

        await sidebar.ReloadSpaceScopeAsync();
        Assert.Contains("no such table: conversations", sidebar.Scene.Status.Content, StringComparison.Ordinal);
    }

    private sealed class CountingConversationRepository : EmptyConversationRepository
    {
        public int GetRecentCalls;
        public override Task<IReadOnlyList<Conversation>> GetRecentAsync(HavenMode? mode, int limit, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref GetRecentCalls);
            return Task.FromResult<IReadOnlyList<Conversation>>([]);
        }
    }

    private sealed class TestDbException(string message) : System.Data.Common.DbException(message);

    private sealed class FailingDbConversationRepository : EmptyConversationRepository
    {
        public override Task<IReadOnlyList<Conversation>> GetRecentAsync(HavenMode? mode, int limit, CancellationToken cancellationToken) =>
            Task.FromException<IReadOnlyList<Conversation>>(new TestDbException("SQLite Error 1: 'no such table: conversations'."));
    }

    private class EmptyConversationRepository : IConversationRepository
    {
        public virtual Task<IReadOnlyList<Conversation>> GetRecentAsync(HavenMode? mode, int limit, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<Conversation>>([]);
        public Task<Conversation?> GetAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult<Conversation?>(null);
        public Task<IReadOnlyList<ChatMessage>> GetMessagesAsync(Guid conversationId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<ChatMessage>>([]);
        public Task UpsertConversationAsync(Conversation conversation, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task AddMessageAsync(ChatMessage message, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task DeleteConversationAsync(Guid id, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class EmptyContainerRepository : IContainerRepository
    {
        public Task<IReadOnlyList<ContainerDefinition>> GetByModeAsync(HavenMode mode, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<ContainerDefinition>>([]);
        public Task<IReadOnlyList<Lesson>> GetLessonsAsync(Guid subjectId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<Lesson>>([]);
        public Task UpsertAsync(ContainerDefinition item, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<Lesson> CreateSubjectAsync(ContainerDefinition item, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task DeleteAsync(Guid id, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task DeleteAndDetachConversationsAsync(Guid id, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task UpsertLessonAsync(Lesson item, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task DeleteLessonAsync(Guid id, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
