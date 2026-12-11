using System.Net;
using System.Text;
using Haven.Application;
using Haven.Core;
using Haven.Infrastructure;

namespace Haven.Infrastructure.Tests;

/// <summary>
/// Direct OpenCode Go provider contract: authorised Go endpoint only (no paid
/// Zen fallback), canonical secret-store credentials with a precise setup
/// blocker when absent, bearer auth to the Go namespace, provider-confirmed
/// usage capture, and real cancellation.
/// </summary>
public sealed class OpenCodeGoModelProviderTests
{
    [Fact]
    public async Task NoKeyHealthReportsSetupBlockerWithoutNetwork()
    {
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        var provider = CreateProvider(handler, apiKey: null);

        var health = await provider.CheckHealthAsync(CancellationToken.None);

        Assert.False(health.IsHealthy);
        Assert.Contains("OpenCode Go is not configured", health.Message, StringComparison.Ordinal);
        Assert.Equal(0, handler.CallCount);
        Assert.False(provider.IsLocal);
        Assert.Equal("opencode-go", provider.Id);
    }

    [Fact]
    public async Task NoKeyModelsAreEmpty()
    {
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        var provider = CreateProvider(handler, apiKey: null);

        var models = await provider.GetModelsAsync(CancellationToken.None);

        Assert.Empty(models);
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public async Task PaidZenEndpointIsRefused()
    {
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        var provider = CreateProvider(handler, apiKey: "test-key", endpoint: "https://opencode.ai/zen/v1/");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            provider.CompleteAsync(
                new OllamaChatRequest("muse-ember-1.1-free", [new OllamaMessage("user", "hi")], EffortLevel.Low),
                CancellationToken.None));

        Assert.Contains("pay-per-use", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public async Task CompleteUsesGoEndpointBearerAuthAndCapturesUsage()
    {
        var handler = new RecordingHandler(_ => JsonResponse("""
            {
              "choices": [{ "message": { "content": "hello from go" } }],
              "usage": { "prompt_tokens": 11, "completion_tokens": 7 }
            }
            """));
        var usage = new ProviderUsageCaptureBuffer();
        var provider = CreateProvider(handler, apiKey: "test-key", usage: usage);

        var text = await provider.CompleteAsync(
            new OllamaChatRequest("muse-ember-1.1-free", [new OllamaMessage("user", "hi")], EffortLevel.Low),
            CancellationToken.None);

        Assert.Equal("hello from go", text);
        Assert.Equal("/zen/go/v1/chat/completions", handler.LastUri?.AbsolutePath);
        Assert.Equal("Bearer", handler.LastAuthorizationScheme);
        var snapshot = usage.Consume("opencode-go", "muse-ember-1.1-free");
        Assert.NotNull(snapshot);
        Assert.Equal(11, snapshot!.InputTokens);
        Assert.Equal(7, snapshot.OutputTokens);
        Assert.Equal(UsageMeasurementKind.ProviderConfirmed, snapshot.Measurement);
    }

    [Fact]
    public async Task ModelsWithKeyAdvertiseRemoteGoModels()
    {
        var handler = new RecordingHandler(_ => JsonResponse("""
            { "data": [{ "id": "muse-ember-1.1-free", "context_length": 262144 }] }
            """));
        var provider = CreateProvider(handler, apiKey: "test-key");

        var models = await provider.GetModelsAsync(CancellationToken.None);

        var model = Assert.Single(models);
        Assert.Equal("opencode-go", model.ProviderId);
        Assert.False(model.IsLocal);
        Assert.Equal("muse-ember-1.1-free", model.Model.Name);
        Assert.Equal(262144, model.ContextWindow);
    }

    [Fact]
    public async Task CancellationPropagates()
    {
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        var provider = CreateProvider(handler, apiKey: "test-key");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            provider.CompleteAsync(
                new OllamaChatRequest("muse-ember-1.1-free", [new OllamaMessage("user", "hi")], EffortLevel.Low),
                cancellation.Token));
    }

    [Fact]
    public async Task SessionHeaderHandlerAddsStableRoutingHeader()
    {
        string? seen = null;
        var inner = new RecordingHandler(request =>
        {
            seen = request.Headers.TryGetValues("x-opencode-session", out var values) ? string.Join(",", values) : null;
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        var handler = new OpenCodeGoSessionHeaderHandler("stable-session-id") { InnerHandler = inner };
        using var client = new HttpClient(handler);

        await client.GetAsync("https://opencode.ai/zen/go/v1/models");

        Assert.Equal("stable-session-id", seen);
        Assert.False(string.IsNullOrWhiteSpace(handler.SessionId));
    }

    [Fact]
    public async Task BuiltInConfigurationDefaultsIncludeDisabledOpenCodeGo()
    {
        using var paths = new TestPaths();
        using var store = new ProviderConfigurationStore(paths);

        var configuration = await store.GetAsync(OpenCodeGoModelProvider.ProviderId, CancellationToken.None);

        Assert.NotNull(configuration);
        Assert.Equal("https://opencode.ai/zen/go/v1/", configuration!.Endpoint);
        Assert.False(configuration.IsEnabled);
        Assert.False(configuration.IsLocal);
        Assert.False(configuration.AllowCloudFallback);
    }

    private sealed class TestPaths : IAppPaths, IDisposable
    {
        public TestPaths()
        {
            DataDirectory = Path.Combine(Path.GetTempPath(),
                "haven-opencode-go-defaults-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(DataDirectory);
            DatabasePath = Path.Combine(DataDirectory, "test.db");
            BrowserProfileDirectory = Path.Combine(DataDirectory, "browser");
            AttachmentsDirectory = Path.Combine(DataDirectory, "attachments");
            LogsDirectory = Path.Combine(DataDirectory, "logs");
            LegacyStatePath = Path.Combine(DataDirectory, "legacy.json");
        }

        public string DataDirectory { get; }
        public string DatabasePath { get; }
        public string BrowserProfileDirectory { get; }
        public string AttachmentsDirectory { get; }
        public string LogsDirectory { get; }
        public string LegacyStatePath { get; }

        public void Dispose()
        {
            try { Directory.Delete(DataDirectory, recursive: true); } catch (IOException) { }
        }
    }

    private static HttpResponseMessage JsonResponse(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    private static OpenCodeGoModelProvider CreateProvider(
        RecordingHandler handler,
        string? apiKey,
        string endpoint = "https://opencode.ai/zen/go/v1/",
        ProviderUsageCaptureBuffer? usage = null) => new(
            new TestHttpClientFactory(handler),
            new TestConfigurationStore(endpoint),
            new TestSecretStore(apiKey),
            usage ?? new ProviderUsageCaptureBuffer());

    private sealed class RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> responseFactory) : HttpMessageHandler
    {
        public int CallCount { get; private set; }
        public Uri? LastUri { get; private set; }
        public string? LastAuthorizationScheme { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CallCount++;
            LastUri = request.RequestUri;
            LastAuthorizationScheme = request.Headers.Authorization?.Scheme;
            return Task.FromResult(responseFactory(request));
        }
    }

    private sealed class TestHttpClientFactory(RecordingHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class TestConfigurationStore(string endpoint) : IProviderConfigurationStore
    {
        private ProviderConfiguration Configuration => new(
            "opencode-go",
            ModelProviderKind.OpenAICompatible,
            "OpenCode Go",
            endpoint,
            true,
            false,
            false,
            new Dictionary<string, string>(),
            DateTimeOffset.UtcNow);

        public Task<IReadOnlyList<ProviderConfiguration>> GetAllAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ProviderConfiguration>>([Configuration]);

        public Task<ProviderConfiguration?> GetAsync(string providerId, CancellationToken cancellationToken) =>
            Task.FromResult<ProviderConfiguration?>(Configuration);

        public Task UpsertAsync(ProviderConfiguration configuration, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task DeleteAsync(string providerId, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class TestSecretStore(string? apiKey) : IProviderSecretStore
    {
        public Task SetAsync(string providerId, string secretName, string secret, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<string?> GetAsync(string providerId, string secretName, CancellationToken cancellationToken) =>
            Task.FromResult(apiKey);
        public Task DeleteAsync(string providerId, string secretName, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
