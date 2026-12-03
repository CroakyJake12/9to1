using Haven.Application;
using Haven.Core;
using Haven.Desktop;
using HavenOS.Home;
using Xunit;

namespace Haven.Desktop.Tests;

/// <summary>V7 unified error presentation: model-picker failures are published through the real
/// shared notification service (retained upsert, source identity and coalescing), not a second
/// app-owned notification store. These tests use the actual service and a controlled repository.</summary>
public sealed class ModelPickerFailureSinkTests
{
    private static readonly HomeModelPickerFailureNotification SaveFailure = new(
        "model-picker:SaveRoute:Conflict:User|chat", "Model route not saved",
        "The route changed before it could be saved.", Recoverable: true);

    [Fact]
    public async Task Identical_failures_retain_one_notification_with_an_open_action()
    {
        var repository = new Repository();
        await using var hub = new ExecutionEventHub(new EventRepository());
        using var service = new HavenNotificationService(repository, hub);
        var observed = new List<HavenNotification>();
        service.Changed += (_, notification) => observed.Add(notification);
        var tab = Guid.NewGuid();
        var sink = new App.UnifiedWorkspaceHost.ModelPickerFailureSink(service, () => tab);

        await sink.PublishAsync(SaveFailure, TestContext.Current.CancellationToken);
        await sink.PublishAsync(SaveFailure, TestContext.Current.CancellationToken);

        var stored = Assert.Single(repository.Items);
        Assert.Equal(HavenNotificationPriority.Warning, stored.Priority);
        Assert.Equal(HavenNotificationKind.Failure, stored.Kind);
        Assert.Equal(HomeModelPickerFailureBridge.SourceId, stored.SourceId);
        Assert.Equal("Model route not saved", stored.Title);
        Assert.Equal(tab, stored.Target.TabId);
        var action = Assert.Single(stored.Actions);
        Assert.Equal("Open model picker", action.Label);
        Assert.Equal(tab, action.Target.TabId);
        Assert.Equal(2, observed.Count);
        Assert.All(observed, notification => Assert.Equal(stored.Id, notification.Id));
        Assert.Equal(stored.Id, observed[0].Id);
    }

    [Fact]
    public async Task Non_recoverable_failure_requires_attention()
    {
        var repository = new Repository();
        await using var hub = new ExecutionEventHub(new EventRepository());
        using var service = new HavenNotificationService(repository, hub);
        var sink = new App.UnifiedWorkspaceHost.ModelPickerFailureSink(service, () => Guid.NewGuid());

        await sink.PublishAsync(SaveFailure with { Recoverable = false }, TestContext.Current.CancellationToken);

        var stored = Assert.Single(repository.Items);
        Assert.Equal(HavenNotificationPriority.AttentionRequired, stored.Priority);
        Assert.True(stored.RequiresAttention);
    }

    [Fact]
    public async Task Missing_current_tab_keeps_the_notification_without_a_dead_action()
    {
        var repository = new Repository();
        await using var hub = new ExecutionEventHub(new EventRepository());
        using var service = new HavenNotificationService(repository, hub);
        var sink = new App.UnifiedWorkspaceHost.ModelPickerFailureSink(service, () => null);

        await sink.PublishAsync(SaveFailure, TestContext.Current.CancellationToken);

        var stored = Assert.Single(repository.Items);
        Assert.Null(stored.Target.TabId);
        Assert.Empty(stored.Actions);
    }

    private sealed class Repository : IHavenNotificationRepository
    {
        public List<HavenNotification> Items { get; } = [];

        public Task UpsertAsync(HavenNotification notification, CancellationToken cancellationToken)
        {
            Items.RemoveAll(item => item.Id == notification.Id);
            Items.Add(notification);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<HavenNotification>> GetRecentAsync(int limit, bool includeDismissed,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<HavenNotification>>(Items.Take(limit).ToArray());

        public Task SetReadAsync(Guid id, bool isRead, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task DismissAsync(Guid id, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class EventRepository : IExecutionEventRepository
    {
        public Task AppendAsync(IReadOnlyList<ExecutionEvent> events, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task<IReadOnlyList<ExecutionEvent>> GetExecutionAsync(Guid executionId,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ExecutionEvent>>([]);

        public Task<IReadOnlyList<ExecutionSummary>> SearchExecutionsAsync(string? query, int limit,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ExecutionSummary>>([]);
    }
}
