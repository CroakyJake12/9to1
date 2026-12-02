using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Haven.Desktop.Services;
using HavenOS.Home.Core;
using Xunit;

namespace Haven.Desktop.Tests;

public sealed class HomeDulcheModelPickerRuntimeTests
{
    private static readonly HomeModelPickerCatalogueEntry Model = new(DulcheSocketModelProvider.ProviderId,
        "test-model", null, "Test model", "Dulche", true, new HashSet<string> { "Text" }, 8192, null, null, null);

    [Fact]
    public async Task Opening_or_reopening_observes_the_daemon_without_starting_or_stopping_a_model()
    {
        using var handler = new ModelHandler((_, _) => Task.FromResult(Reply(State("loaded"))));
        var runtime = Runtime(handler, ownerToken: TestContext.Current.CancellationToken);
        Assert.True((await runtime.ObserveAsync(Model, TestContext.Current.CancellationToken))!.IsReady);
        Assert.True((await runtime.ObserveAsync(Model, TestContext.Current.CancellationToken))!.IsReady);
        Assert.Equal(new[] { "GET /v1/models/test-model", "GET /v1/models/test-model" }, handler.Requests);
    }

    [Fact]
    public async Task Explicit_preparation_loads_once_and_reports_only_observed_service_phases()
    {
        var reads = 0;
        using var handler = new ModelHandler((request, _) => Task.FromResult(Reply(
            request.Method == HttpMethod.Post ? State("loading") : State(++reads == 1 ? "unloaded" : "loaded"))));
        var phases = new List<string>();
        var result = await Runtime(handler, ownerToken: TestContext.Current.CancellationToken).PrepareAsync(Model, state => phases.Add(state.State),
            TestContext.Current.CancellationToken);

        Assert.True(result.IsReady);
        Assert.Equal(new[] { "unloaded", "loading", "loaded" }, phases);
        Assert.Equal(new[] { "GET /v1/models/test-model", "POST /v1/models/test-model/load",
            "GET /v1/models/test-model" }, handler.Requests);
    }

    [Fact]
    public async Task Rejoining_an_existing_load_never_submits_a_second_transition()
    {
        var reads = 0;
        using var handler = new ModelHandler((_, _) => Task.FromResult(Reply(State(++reads == 1 ? "loading" : "loaded"))));
        var result = await Runtime(handler, ownerToken: TestContext.Current.CancellationToken).PrepareAsync(Model, _ => { }, TestContext.Current.CancellationToken);
        Assert.True(result.IsReady);
        Assert.All(handler.Requests, request => Assert.StartsWith("GET ", request));
    }

    [Fact]
    public async Task Failed_loading_keeps_the_real_service_error_and_never_reports_ready()
    {
        var reads = 0;
        using var handler = new ModelHandler((request, _) => Task.FromResult(Reply(
            request.Method == HttpMethod.Post ? State("loading") : ++reads == 1 ? State("unloaded") :
            State("failed", error: "CUDA allocation failed: only 2048 MiB available."))));
        var phases = new List<HomeModelPickerRuntimeSnapshot>();
        var result = await Runtime(handler, ownerToken: TestContext.Current.CancellationToken).PrepareAsync(Model, phases.Add, TestContext.Current.CancellationToken);
        Assert.False(result.IsReady);
        Assert.False(result.IsBusy);
        Assert.True(result.CanPrepare);
        Assert.Contains("2048 MiB", result.Message);
        Assert.DoesNotContain(phases, phase => phase.IsReady);
    }

    [Fact]
    public async Task Stopping_observation_does_not_cancel_an_admitted_service_request_or_unload()
    {
        using var observation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var owner = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var admitted = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new ModelHandler(async (request, token) =>
        {
            if (request.Method != HttpMethod.Post) return Reply(State("unloaded"));
            admitted.TrySetResult(token);
            await release.Task.WaitAsync(token);
            return Reply(State("loading"));
        });
        var operation = Runtime(handler, ownerToken: owner.Token).PrepareAsync(Model, _ => { }, observation.Token);
        var admissionToken = await admitted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        observation.Cancel();
        Assert.False(admissionToken.IsCancellationRequested);
        release.TrySetResult();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => operation);
        Assert.Equal(new[] { "GET /v1/models/test-model", "POST /v1/models/test-model/load" }, handler.Requests);
        Assert.False(owner.IsCancellationRequested);
    }

    [Theory]
    [InlineData("training_window", "suspended")]
    [InlineData("swarm_residency", "suspended")]
    [InlineData("training_window", "loaded")]
    [InlineData("swarm_residency", "loaded")]
    public async Task An_operation_owned_by_training_or_a_worker_is_observed_without_transition(string owner, string initialState)
    {
        var state = State(initialState);
        state[owner] = new JsonObject { ["owner"] = "existing-operation" };
        using var handler = new ModelHandler((_, _) => Task.FromResult(Reply(state)));
        var result = await Runtime(handler, ownerToken: TestContext.Current.CancellationToken).PrepareAsync(Model, _ => { }, TestContext.Current.CancellationToken);

        Assert.False(result.CanPrepare);
        Assert.False(result.IsReady);
        Assert.Contains("currently owns this model", result.Message);
        Assert.Equal(new[] { "GET /v1/models/test-model" }, handler.Requests);
    }

    [Fact]
    public async Task A_retired_picker_cannot_start_a_new_transition()
    {
        using var handler = new ModelHandler((_, _) => Task.FromResult(Reply(State("unloaded"))));
        var result = await Runtime(handler, canStart: false, ownerToken: TestContext.Current.CancellationToken).PrepareAsync(Model, _ => { }, TestContext.Current.CancellationToken);
        Assert.False(result.IsReady);
        Assert.Contains("changed before loading", result.Message);
        Assert.Equal(new[] { "GET /v1/models/test-model" }, handler.Requests);
    }

    [Fact]
    public async Task Explicitly_choosing_a_suspended_model_uses_the_guarded_resume_endpoint()
    {
        using var handler = new ModelHandler((request, _) => Task.FromResult(Reply(
            State(request.Method == HttpMethod.Post ? "loaded" : "suspended"))));
        var result = await Runtime(handler, ownerToken: TestContext.Current.CancellationToken).PrepareAsync(Model, _ => { }, TestContext.Current.CancellationToken);
        Assert.True(result.IsReady);
        Assert.Equal(new[] { "GET /v1/models/test-model", "POST /v1/models/test-model/resume" }, handler.Requests);
    }

    [Fact]
    public async Task A_mismatched_runtime_identity_is_not_accepted_as_ready()
    {
        var state = State("loaded");
        state["id"] = "another-model";
        using var handler = new ModelHandler((_, _) => Task.FromResult(Reply(state)));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            Runtime(handler, ownerToken: TestContext.Current.CancellationToken).ObserveAsync(Model, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Other_providers_are_not_misrepresented_as_resident_or_sent_to_Dulche()
    {
        using var handler = new ModelHandler((_, _) => throw new InvalidOperationException("No Dulche request expected."));
        var result = await Runtime(handler, ownerToken: TestContext.Current.CancellationToken).PrepareAsync(Model with { ProviderId = "remote", IsLocal = false },
            _ => { }, TestContext.Current.CancellationToken);
        Assert.Equal("on-demand", result.State);
        Assert.False(result.IsReady);
        Assert.Empty(handler.Requests);
    }

    private static HomeDulcheModelPickerRuntime Runtime(ModelHandler handler, bool canStart = true,
        CancellationToken ownerToken = default) =>
        new(new DulcheLocalClient(null!, handler), _ => Task.FromResult(canStart), ownerToken)
        { PollInterval = TimeSpan.Zero };

    private static JsonObject State(string state, string? error = null) => new()
    {
        ["id"] = Model.ModelId, ["state"] = state, ["can_start"] = true,
        ["serving_supported"] = true, ["error"] = error
    };

    private static HttpResponseMessage Reply(JsonNode state) =>
        new(HttpStatusCode.OK) { Content = new StringContent(state.ToJsonString(), Encoding.UTF8, "application/json") };

    private sealed class ModelHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond)
        : HttpMessageHandler
    {
        internal List<string> Requests { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Requests.Add(request.Method + " " + request.RequestUri!.AbsolutePath);
            return respond(request, token);
        }
    }
}
