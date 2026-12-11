using System.Net;
using System.Text;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.ViewModels;
using Haven.Infrastructure;

namespace Haven.Desktop.Tests;

/// <summary>
/// Secure in-app setup for the managed OpenCode Go route: the provider is
/// discoverable before any key exists, shows the exact setup blocker, refuses
/// the pay-per-use Zen endpoint before storing anything, and stores the key
/// only in the canonical credential store with cloud fallback never enabled.
/// </summary>
public sealed class OpenCodeGoProviderSettingsTests
{
    [Fact]
    public async Task RefreshShowsOpenCodeGoWithExactSetupBlockerWhenNoKeyIsStored()
    {
        await using var fixture = new Fixture();

        await fixture.ViewModel.RefreshCommand.ExecuteAsync();

        var item = fixture.Item(OpenCodeGoModelProvider.ProviderId);
        Assert.False(item.IsConnected);
        Assert.Contains("OpenCode Go is not configured", item.Status, StringComparison.Ordinal);
        Assert.Contains("https://opencode.ai/auth", item.Status, StringComparison.Ordinal);
        Assert.Equal("https://opencode.ai/zen/go/v1/", item.Endpoint);
        Assert.Empty(fixture.Methods);
    }

    [Fact]
    public async Task ConnectRefusesPaidZenEndpointBeforeStoringSecretOrConfiguration()
    {
        await using var fixture = new Fixture();
        await fixture.ViewModel.RefreshCommand.ExecuteAsync();
        var item = fixture.Item(OpenCodeGoModelProvider.ProviderId);
        item.ApiKey = "fixture-key";
        item.Endpoint = "https://opencode.ai/zen/v1/";

        await fixture.ViewModel.ConnectCommand.ExecuteAsync(item);

        Assert.False(item.IsConnected);
        Assert.Contains("pay-per-use", item.Status, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(fixture.Configurations.Saved);
        Assert.Empty(fixture.Secrets.Writes);
    }

    [Fact]
    public async Task ConnectStoresKeyOnlyInSecretStoreAndNeverEnablesCloudFallback()
    {
        await using var fixture = new Fixture();
        await fixture.ViewModel.RefreshCommand.ExecuteAsync();
        var item = fixture.Item(OpenCodeGoModelProvider.ProviderId);
        item.ApiKey = "fixture-key";

        await fixture.ViewModel.ConnectCommand.ExecuteAsync(item);

        var saved = Assert.Single(fixture.Configurations.Saved);
        Assert.Equal(OpenCodeGoModelProvider.ProviderId, saved.Id);
        Assert.True(saved.IsEnabled);
        Assert.False(saved.IsLocal);
        Assert.False(saved.AllowCloudFallback);
        Assert.Equal("https://opencode.ai/zen/go/v1/", saved.Endpoint);
        Assert.Contains(OpenCodeGoModelProvider.ProviderId, fixture.Secrets.Writes);
        Assert.Equal("", item.ApiKey);
        Assert.True(item.IsConnected);
    }

    private sealed class Fixture : IHttpClientFactory, IAsyncDisposable
    {
        private readonly Handler _handler = new();
        public ConfigurationStore Configurations { get; } = new();
        public SecretStore Secrets { get; } = new();
        public List<string> Methods { get; } = [];
        public ProviderConnectionsViewModel ViewModel { get; }

        public Fixture()
        {
            IModelProvider[] providers =
            [
                new OpenCodeGoModelProvider(this, Configurations, Secrets, new ProviderUsageCaptureBuffer())
            ];
            ViewModel = new(new ModelProviderRegistry(providers), Configurations, Secrets,
                new EmptyCalendarRegistry(), new EmptyPlanner());
        }

        public ProviderConnectionItemViewModel Item(string id) =>
            Assert.Single(ViewModel.Items, item => item.Id == id);

        public HttpClient CreateClient(string name) => new(_handler, disposeHandler: false);

        public async ValueTask DisposeAsync()
        {
            await ViewModel.RefreshCommand.DisposeAsync();
            await ViewModel.ConnectCommand.DisposeAsync();
            await ViewModel.TestCommand.DisposeAsync();
            await ViewModel.DisconnectCommand.DisposeAsync();
            _handler.Dispose();
        }

        private sealed class Handler : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var json = "{\"data\":[{\"id\":\"muse-ember-1.1-free\"}]}";
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                });
            }
        }
    }

    private sealed class ConfigurationStore : IProviderConfigurationStore
    {
        private readonly Dictionary<string, ProviderConfiguration> _items = new()
        {
            [OpenCodeGoModelProvider.ProviderId] = new(
                OpenCodeGoModelProvider.ProviderId, ModelProviderKind.OpenAICompatible, "OpenCode Go",
                OpenCodeGoModelProvider.DefaultEndpointForConfiguration, false, false, false,
                new Dictionary<string, string>(), DateTimeOffset.UtcNow)
        };
        public List<ProviderConfiguration> Saved { get; } = [];
        public Task<IReadOnlyList<ProviderConfiguration>> GetAllAsync(CancellationToken token) =>
            Task.FromResult<IReadOnlyList<ProviderConfiguration>>(_items.Values.ToArray());
        public Task<ProviderConfiguration?> GetAsync(string id, CancellationToken token) =>
            Task.FromResult<ProviderConfiguration?>(_items.GetValueOrDefault(id));
        public Task UpsertAsync(ProviderConfiguration configuration, CancellationToken token)
        {
            _items[configuration.Id] = configuration;
            Saved.Add(configuration);
            return Task.CompletedTask;
        }
        public Task DeleteAsync(string id, CancellationToken token) => throw new NotSupportedException();
    }

    private sealed class SecretStore : IProviderSecretStore
    {
        private readonly Dictionary<string, string> _values = [];
        public List<string> Writes { get; } = [];
        public Task<string?> GetAsync(string providerId, string name, CancellationToken token) =>
            Task.FromResult<string?>(_values.GetValueOrDefault(providerId));
        public Task SetAsync(string providerId, string name, string value, CancellationToken token)
        {
            Writes.Add(providerId);
            _values[providerId] = value;
            return Task.CompletedTask;
        }
        public Task DeleteAsync(string providerId, string name, CancellationToken token) => Task.CompletedTask;
    }

    private sealed class EmptyCalendarRegistry : ICalendarSyncProviderRegistry
    {
        public IReadOnlyList<ICalendarSyncProvider> Providers => [];
        public ICalendarSyncProvider Get(CalendarProviderKind kind) => throw new NotSupportedException();
    }

    // Settings refresh may observe calendar accounts; any unrelated planner effect fails immediately.
    private sealed class EmptyPlanner : IPlannerRepository
    {
        public Task EnsureDefaultsAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<PlannerCollection>> GetCollectionsAsync(bool includeArchived, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task UpsertCollectionAsync(PlannerCollection collection, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task ArchiveCollectionAsync(Guid id, bool archived, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<PlannerTask?> GetTaskAsync(Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<PlannerTask>> GetTasksAsync(PlannerTaskQuery query, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task UpsertTaskAsync(PlannerTask task, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task CompleteTaskAsync(Guid id, DateTimeOffset completedAt, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task DeleteTaskAsync(Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<PlannerTaskCompletion>> GetCompletionHistoryAsync(Guid taskId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<PlannerCalendar>> GetCalendarsAsync(bool visibleOnly, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task UpsertCalendarAsync(PlannerCalendar calendar, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<PlannerEvent>> GetEventsAsync(DateTimeOffset rangeStart, DateTimeOffset rangeEnd, Guid? calendarId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<PlannerEvent?> GetEventAsync(Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task UpsertEventAsync(PlannerEvent plannerEvent, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task DeleteEventAsync(Guid id, DateTimeOffset deletedAt, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<CalendarAccount>> GetCalendarAccountsAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<CalendarAccount>>([]);
        public Task UpsertCalendarAccountAsync(CalendarAccount account, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<CalendarConflict>> GetUnresolvedConflictsAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task ResolveConflictAsync(Guid id, CalendarConflictResolution resolution, DateTimeOffset resolvedAt, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<PlannerReminder>> GetDueRemindersAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task MarkReminderDeliveredAsync(PlannerReminder reminder, DateTimeOffset deliveredAt, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task ApplyProposalAsync(PlannerChangeProposal proposal, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
