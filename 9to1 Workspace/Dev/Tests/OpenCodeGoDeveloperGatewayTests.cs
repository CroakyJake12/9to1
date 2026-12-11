using System.Net;
using System.Text;
using HavenOS.Apps.Dev.Autonomous;
using Xunit;

namespace HavenOS.Apps.Dev.Tests;

/// <summary>
/// Managed OpenCode Go admission for the native mission engine: exact setup
/// blocker with no network when the canonical store holds no key, authorised
/// Go endpoint only (pay-per-use Zen refused), bearer + stable session header,
/// SSE streaming with provider-confirmed usage, real cancellation through
/// StopRunAsync, and explicit per-model composite routing with no fallback.
/// </summary>
public sealed class OpenCodeGoDeveloperGatewayTests
{
    [Fact]
    public async Task NoKeyStatusThrowsExactSetupBlockerAndMakesNoNetworkCall()
    {
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using var gateway = new OpenCodeGoDeveloperGateway(_ => Task.FromResult<string?>(null), handler);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            gateway.GetStatusAsync(CancellationToken.None));

        Assert.Equal(OpenCodeGoDeveloperGateway.SetupBlockerMessage, error.Message);
        Assert.Equal(0, handler.CallCount);
        Assert.Empty(gateway.AdvertisedModelIds);
    }

    [Fact]
    public async Task NoKeyCompletionThrowsExactSetupBlockerWithoutNetwork()
    {
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using var gateway = new OpenCodeGoDeveloperGateway(_ => Task.FromResult<string?>(null), handler);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            gateway.StreamCompletionAsync(Request("muse-ember-1.1-free"), cancellationToken: CancellationToken.None));

        Assert.Equal(OpenCodeGoDeveloperGateway.SetupBlockerMessage, error.Message);
        Assert.Contains("https://opencode.ai/auth", error.Message);
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public void PaidZenEndpointIsRefusedAtConstruction()
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            new OpenCodeGoDeveloperGateway(_ => Task.FromResult<string?>("test-key"),
                endpoint: "https://opencode.ai/zen/v1/"));

        Assert.Contains("pay-per-use", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task StatusWithKeyAdvertisesEntitledModelsWithServerContext()
    {
        var handler = new RecordingHandler(_ => JsonResponse("""
            { "data": [{ "id": "muse-ember-1.1-free", "name": "Muse Ember 1.1 Free", "limit": { "context": 1048576 } }] }
            """));
        using var gateway = new OpenCodeGoDeveloperGateway(_ => Task.FromResult<string?>("test-key"), handler, sessionId: "stable-session");

        var status = await gateway.GetStatusAsync(CancellationToken.None);

        Assert.Equal("ready", status.Phase);
        var model = Assert.Single(status.Models);
        Assert.Equal("muse-ember-1.1-free", model.Id);
        Assert.Equal(1048576, model.ContextLength);
        Assert.True(model.IsLoaded);
        Assert.Equal(OpenCodeGoDeveloperGateway.ProviderId, model.Ownership);
        Assert.Contains("muse-ember-1.1-free", gateway.AdvertisedModelIds);
        Assert.Equal("Bearer", handler.LastAuthorizationScheme);
        Assert.Equal("stable-session", handler.LastSessionHeader);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task BlankKeyIsTreatedAsMissing(string key)
    {
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using var gateway = new OpenCodeGoDeveloperGateway(_ => Task.FromResult<string?>(key), handler);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            gateway.GetStatusAsync(CancellationToken.None));

        Assert.Equal(OpenCodeGoDeveloperGateway.SetupBlockerMessage, error.Message);
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public async Task StreamCompletionReturnsContentUsageAndRunIdentity()
    {
        var handler = new StreamingHandler();
        using var gateway = new OpenCodeGoDeveloperGateway(
            _ => Task.FromResult<string?>("test-key"), handler, sessionId: "stable-session");
        string? startedRun = null;

        var result = await gateway.StreamCompletionAsync(
            Request("muse-ember-1.1-free"),
            onChunk: _ => { },
            onRunStarted: id => startedRun = id,
            CancellationToken.None);

        Assert.Equal("hello", result.Content);
        Assert.Equal("stop", result.FinishReason);
        Assert.Equal(11, result.PromptTokens);
        Assert.Equal(3, result.CompletionTokens);
        Assert.Equal(startedRun, result.RunId);
        Assert.StartsWith("opencode-go-", result.RunId);
        Assert.Equal("/zen/go/v1/chat/completions", handler.LastUri?.AbsolutePath);
        Assert.Equal("stable-session", handler.LastSessionHeader);
    }

    [Fact]
    public async Task StopRunCancelsABlockedStream()
    {
        var handler = new BlockingHandler();
        using var gateway = new OpenCodeGoDeveloperGateway(_ => Task.FromResult<string?>("test-key"), handler);
        string? startedRun = null;
        var completion = gateway.StreamCompletionAsync(
            Request("muse-ember-1.1-free"),
            onRunStarted: id => startedRun = id,
            cancellationToken: CancellationToken.None);
        await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));

        await gateway.StopRunAsync(startedRun!);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => completion);
    }

    [Fact]
    public async Task StopUnknownRunIsUnconfirmed()
    {
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using var gateway = new OpenCodeGoDeveloperGateway(_ => Task.FromResult<string?>("test-key"), handler);

        var error = await Assert.ThrowsAsync<IOException>(() =>
            gateway.StopRunAsync("opencode-go-does-not-exist"));

        Assert.Contains("unconfirmed", error.Message);
    }

    [Fact]
    public async Task CompositeRoutesCloudModelToGoAndLocalModelToSocket()
    {
        var local = new FakeLocalGateway();
        var handler = new StreamingHandler();
        using var cloud = new OpenCodeGoDeveloperGateway(_ => Task.FromResult<string?>("test-key"), handler);
        var composite = new CompositeDeveloperGateway(local, cloud);

        // Cold cache: the documented free-route model is admitted to Go explicitly.
        Assert.True(composite.IsCloudModel("muse-ember-1.1-free"));
        Assert.False(composite.IsCloudModel("qwen3.8-27b-cpu"));

        var status = await composite.GetStatusAsync(CancellationToken.None);
        var ids = status.Models.Select(m => m.Id).ToArray();
        Assert.Contains("local-model", ids);
        Assert.Contains("muse-ember-1.1-free", ids);

        var cloudResult = await composite.StreamCompletionAsync(Request("muse-ember-1.1-free"), cancellationToken: CancellationToken.None);
        // Cloud route must not touch the local gateway.
        Assert.Equal("hello", cloudResult.Content);
        Assert.Equal(0, local.CompletionCalls);

        await composite.StreamCompletionAsync(Request("local-model"), cancellationToken: CancellationToken.None);
        Assert.Equal("local", local.LastRoute);
        Assert.Equal(1, local.CompletionCalls);
    }

    [Fact]
    public async Task CompositeCloudModelWithoutKeySurfacesBlockerInsteadOfLocalFallback()
    {
        var local = new FakeLocalGateway();
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using var cloud = new OpenCodeGoDeveloperGateway(_ => Task.FromResult<string?>(null), handler);
        var composite = new CompositeDeveloperGateway(local, cloud);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            composite.StreamCompletionAsync(Request("muse-ember-1.1-free"), cancellationToken: CancellationToken.None));

        Assert.Equal(OpenCodeGoDeveloperGateway.SetupBlockerMessage, error.Message);
        Assert.Equal(0, local.CompletionCalls);
        Assert.Equal(0, handler.CallCount);
    }

    private static DeveloperCompletionRequest Request(string model) => new(
        model,
        [new DeveloperChatMessage("user", "Say hello")],
        MaxTokens: 128);

    private static HttpResponseMessage JsonResponse(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    private sealed class RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> factory) : HttpMessageHandler
    {
        public int CallCount { get; private set; }
        public string? LastAuthorizationScheme { get; private set; }
        public string? LastSessionHeader { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CallCount++;
            LastAuthorizationScheme = request.Headers.Authorization?.Scheme;
            LastSessionHeader = request.Headers.TryGetValues("x-opencode-session", out var values)
                ? string.Join(",", values) : null;
            return Task.FromResult(factory(request));
        }
    }

    private sealed class StreamingHandler : HttpMessageHandler
    {
        public Uri? LastUri { get; private set; }
        public string? LastSessionHeader { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LastUri = request.RequestUri;
            LastSessionHeader = request.Headers.TryGetValues("x-opencode-session", out var values)
                ? string.Join(",", values) : null;
            if (request.RequestUri?.AbsolutePath.EndsWith("/models", StringComparison.Ordinal) == true)
            {
                return Task.FromResult(JsonResponse("""
                    { "data": [{ "id": "muse-ember-1.1-free", "name": "Muse Ember 1.1 Free", "limit": { "context": 1048576 } }] }
                    """));
            }
            const string sse = """
                data: {"choices":[{"delta":{"content":"hel"},"finish_reason":null}]}

                data: {"choices":[{"delta":{"content":"lo"},"finish_reason":"stop"}],"usage":{"prompt_tokens":11,"completion_tokens":3}}

                data: [DONE]

                """;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(sse, Encoding.UTF8, "text/event-stream")
            });
        }
    }

    private sealed class BlockingHandler : HttpMessageHandler
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
            throw new InvalidOperationException("unreachable");
        }
    }

    private sealed class FakeLocalGateway : IDeveloperModelGateway
    {
        public int CompletionCalls { get; private set; }
        public string LastRoute { get; private set; } = "";

        public Task<DeveloperDulcheStatus> GetStatusAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new DeveloperDulcheStatus(
                "ready", false,
                [new DeveloperModelInfo("local-model", "Local", "ready", "CPU", 32768, 1, "test", "local", false)],
                new DeveloperResourceSnapshot(16384, 32768, 1L << 40, null, []),
                0));

        public Task<int> CountTokensAsync(string modelId, IReadOnlyList<DeveloperChatMessage> messages, CancellationToken cancellationToken = default) =>
            Task.FromResult(1);

        public Task<DeveloperCompletionResult> StreamCompletionAsync(
            DeveloperCompletionRequest request,
            Action<DeveloperStreamChunk>? onChunk = null,
            Action<string>? onRunStarted = null,
            CancellationToken cancellationToken = default)
        {
            CompletionCalls++;
            LastRoute = "local";
            onRunStarted?.Invoke("local-run-1");
            return Task.FromResult(new DeveloperCompletionResult(
                "local-run-1", request.ModelId, "local-result", "", "stop", 1, 1, null, TimeSpan.Zero));
        }

        public Task StopRunAsync(string dulcheRunId, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
