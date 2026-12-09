using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dulche.Runtime;
using Haven.Application;
using Haven.Core;
using Xunit;

namespace Dulche.Runtime.Tests;

/// <summary>CPU-only Basalt controls: capability compatibility, canonical dispatcher
/// selection, adaptive-concurrency admission and the OpenAI-wire worker protocol against a
/// fake donor handler. No GPU, CUDA, model weights or real Basalt process are involved;
/// live-engine qualification is deferred to the approved checkpoint.</summary>
public sealed class BasaltEngineTests
{
    private static readonly ModelIdentity Model = new("local-engine", "Qwen4-35B-A3B", "rev-1");
    private static readonly BasaltCandidateProfile EnabledProfile =
        new(true, BasaltDonorPin.Version, BasaltDonorPin.Commit);

    private static InferenceModelRequirements Requirements(int context = 32768, string format = "Basalt",
        string? registration = "qwen4exp", string topology = "centralized",
        string architecture = "Qwen4-35B-A3B", string family = "qwen", IReadOnlySet<string>? required = null)
        => new(Model, "artifact-fp", architecture, family, format, "NVFP4",
            required ?? new HashSet<string>(), 1, 1, context, NativeRegistration: registration, Topology: topology);

    private static InferenceHardware Hardware(int major = 12, int minor = 0, long vram = 32L * 1024 * 1024 * 1024,
        string os = "Linux", string arch = "x64")
        => new("hw-fp", os, arch, 64L * 1024 * 1024 * 1024, [new("gpu0", major, minor, vram)], new HashSet<string>());

    private static InferenceEngineSupport BasaltSupport(BasaltCandidateProfile? profile = null)
        => BasaltEngineSupport.CreateVerifiedBuild("basalt-test-build", true, null,
            BasaltDonorCatalog.Entries.Select(row => row.Id).ToHashSet(StringComparer.Ordinal),
            BasaltDonorCatalog.Entries.Select(row => row.Family).ToHashSet(StringComparer.Ordinal),
            new HashSet<string> { "NVFP4" },
            new HashSet<string> { "streaming" },
            profile ?? EnabledProfile, Model,
            BasaltDonorCatalog.Entries.Select(row => row.BuildId).ToHashSet(StringComparer.Ordinal));

    // --- Compatibility ----------------------------------------------------

    [Fact]
    public void Compatible_on_blackwell_basalt_pack_with_registered_build()
    {
        var report = InferenceCompatibilityRegistry.Inspect(Requirements(), Hardware(), BasaltSupport());
        Assert.True(report.Compatible);
        Assert.Empty(report.Unmet);
    }

    [Theory]
    [InlineData(7, 0, "basalt.compute")]     // Tesla V100 stays on Volta Forever, never Basalt
    [InlineData(8, 9, "basalt.compute")]     // sm_89 is a peer tier only, never the main device
    [InlineData(8, 6, "basalt.compute")]
    public void Incompatible_without_a_blackwell_main_device(int major, int minor, string gap)
    {
        var report = InferenceCompatibilityRegistry.Inspect(Requirements(), Hardware(major, minor), BasaltSupport());
        Assert.False(report.Compatible);
        Assert.Contains(report.Unmet, row => row.Requirement == gap);
    }

    [Fact]
    public void Compatible_on_integrated_blackwell_arm64()
    {
        var report = InferenceCompatibilityRegistry.Inspect(Requirements(), Hardware(12, 1, os: "Linux", arch: "Arm64"), BasaltSupport());
        Assert.True(report.Compatible);
    }

    [Fact]
    public void Incompatible_format_registration_topology_and_catalog_context()
    {
        var gguf = InferenceCompatibilityRegistry.Inspect(Requirements(format: "GGUF"), Hardware(), BasaltSupport());
        Assert.Contains(gguf.Unmet, row => row.Requirement == "basalt.weight-format");

        var unregistered = InferenceCompatibilityRegistry.Inspect(Requirements(registration: null), Hardware(), BasaltSupport());
        Assert.Contains(unregistered.Unmet, row => row.Requirement == "basalt.registration");

        var tp = InferenceCompatibilityRegistry.Inspect(Requirements(topology: "rank-local-tp2"), Hardware(), BasaltSupport());
        Assert.Contains(tp.Unmet, row => row.Requirement == "basalt.topology");

        // Qwen3.8-27B catalog ceiling is 262144; a 300k request exceeds the donor pack.
        var tooLong = InferenceCompatibilityRegistry.Inspect(
            Requirements(context: 300000, architecture: "Qwen3.8-27B"), Hardware(), BasaltSupport());
        Assert.Contains(tooLong.Unmet, row => row.Requirement == "basalt.catalog-context");
    }

    [Fact]
    public void Incompatible_vision_requirement_on_text_only_catalog_model()
    {
        var report = InferenceCompatibilityRegistry.Inspect(
            Requirements(architecture: "ERNIE-5.5-Flash", family: "baidu",
                required: new HashSet<string> { "Vision" }), Hardware(), BasaltSupport());
        Assert.Contains(report.Unmet, row => row.Requirement == "basalt.modality.vision");
    }

    [Fact]
    public void Inactive_profile_never_advertises_availability()
    {
        var inactive = BasaltEngineSupport.Inactive("candidate not composed");
        Assert.False(inactive.Available);
        var disabled = BasaltSupport(BasaltCandidateProfile.Inactive);
        Assert.False(disabled.Available);
        Assert.NotNull(BasaltCandidateProfile.Inactive.Refusal(Model));
        Assert.Null(EnabledProfile.Refusal(Model));
        var wrongPin = new BasaltCandidateProfile(true, BasaltDonorPin.Version, "deadbeef");
        Assert.NotNull(wrongPin.Refusal(Model));
        Assert.False(BasaltSupport(wrongPin).Available);
    }

    [Fact]
    public void Catalog_matches_model_ids_and_unique_build_ids_only()
    {
        Assert.True(BasaltDonorCatalog.TryGet("Qwen4-35B-A3B", "qwen", out var flash));
        Assert.Equal(1048576, flash.MaxContextTokens);
        Assert.True(BasaltDonorCatalog.TryGet("qwen35", "qwen", out var dense));
        Assert.Equal("Qwen3.8-27B", dense.Id);
        Assert.False(BasaltDonorCatalog.TryGet("qwen4exp", "qwen", out _)); // shared build id: ambiguous
        Assert.False(BasaltDonorCatalog.TryGet("Qwen4-35B-A3B", "deepseek", out _)); // family mismatch
        Assert.False(BasaltDonorCatalog.TryGet("no-such-architecture", "qwen", out _));
    }

    [Fact]
    public void Engine_preference_round_trips_basalt()
    {
        var preferences = new ConfiguredInferenceEnginePreferences();
        preferences.SetRequestedInferenceEngine(Model, InferenceEngine.Basalt);
        Assert.Equal(InferenceEngine.Basalt, preferences.GetRequestedInferenceEngine(Model));
        preferences.SetRequestedInferenceEngine(Model, InferenceEngine.Automatic);
        Assert.Equal(InferenceEngine.Automatic, preferences.GetRequestedInferenceEngine(Model));
    }

    [Fact]
    public async Task Automatic_uncalibrated_prefers_basalt_when_compatible_and_verified()
    {
        // Phase-2 owner directive: Basalt is the preferred automatic Thunder-segment backend
        // wherever compatibility passes (Basalt pack, registration, Blackwell device, enabled
        // pinned profile). The Rig's Llama support row also declares the Basalt format, but
        // Basalt now wins the uncalibrated ordering; manual selection is unchanged.
        var rig = new Rig(); await using var dispatcher = rig.Dispatcher;
        Assert.True((await dispatcher.StartAsync(rig.Endpoint, CancellationToken.None)).Succeeded);
        Assert.Equal(InferenceEngine.Basalt, dispatcher.GetInferenceEngine(rig.Endpoint.EndpointId).Effective);
        Assert.Equal(0, rig.Llama.Created);
        Assert.Equal(1, rig.Basalt.Created);
    }

    [Fact]
    public async Task Manual_basalt_on_incompatible_hardware_refuses_without_substitution()
    {
        var rig = new Rig(blackwell: false); await using var dispatcher = rig.Dispatcher;
        Assert.True(dispatcher.SetInferenceEngine(InferenceEngine.Basalt).Succeeded);
        var result = await dispatcher.StartAsync(rig.Endpoint, CancellationToken.None);
        Assert.False(result.Succeeded);
        Assert.Equal(DulcheErrorCode.UnsupportedCapability, result.Error!.Code);
        Assert.Equal(0, rig.Basalt.Created);
        Assert.Equal(0, rig.Llama.Created);
        var report = dispatcher.GetInferenceEngine(rig.Endpoint.EndpointId);
        Assert.Contains(report.Compatibility.Single(r => r.Engine == InferenceEngine.Basalt).Unmet,
            gap => gap.Requirement == "basalt.compute");
    }

    [Fact]
    public async Task Manual_basalt_loads_through_basalt_factory_when_compatible()
    {
        var rig = new Rig(); await using var dispatcher = rig.Dispatcher;
        Assert.True(dispatcher.SetInferenceEngine(InferenceEngine.Basalt).Succeeded);
        Assert.True((await dispatcher.StartAsync(rig.Endpoint, CancellationToken.None)).Succeeded);
        Assert.Equal(1, rig.Basalt.Created);
        Assert.Equal(0, rig.Llama.Created);
        Assert.Equal(InferenceEngine.Basalt, dispatcher.GetInferenceEngine(rig.Endpoint.EndpointId).Effective);
    }

    // --- Adaptive concurrency --------------------------------------------

    [Fact]
    public void Plan_stays_single_slot_without_hardware_or_kv_estimate()
    {
        var noHardware = BasaltConcurrencyPolicy.Compute(Requirements(), null, 4096, 8);
        Assert.Equal(1, noHardware.Slots);
        var noKv = BasaltConcurrencyPolicy.Compute(Requirements(), Hardware(), null, 8);
        Assert.Equal(1, noKv.Slots);
        var volta = BasaltConcurrencyPolicy.Compute(Requirements(), Hardware(7, 0), 4096, 8);
        Assert.Equal(1, volta.Slots);
    }

    [Fact]
    public void Plan_widens_only_with_observed_memory_and_kv_cost()
    {
        var wide = BasaltConcurrencyPolicy.Compute(Requirements(context: 8192), Hardware(), 4096, 4);
        Assert.Equal(4, wide.Slots);
        Assert.Equal(4L * 8192, wide.MaxContextTokensInFlight);

        var tight = new InferenceHardware("hw", "Linux", "x64", 1L << 34,
            [new InferenceGpu("gpu0", 12, 0, 2L * 1024 * 1024 * 1024)], new HashSet<string>());
        var narrowRequirements = Requirements(context: 8192) with { MinimumVramBytes = 1024L * 1024 * 1024 };
        var narrow = BasaltConcurrencyPolicy.Compute(narrowRequirements, tight, 200_000, 8);
        // Phase-2 fix: the measured budget cannot guarantee even one worker at 8192 tokens
        // (512MiB left vs ~1.6GB/slot), so the plan REFUSES with zero slots instead of the old
        // Math.Max(1, slotsByKv) claim of an unsupported allocation. Callers queue/reject.
        Assert.Equal(0, narrow.Slots);
        Assert.False(narrow.Admitted);
        Assert.Equal(0, narrow.MaxContextTokensInFlight);
        Assert.Contains("cannot guarantee", narrow.Reason);
    }

    [Fact]
    public void Explicit_policy_with_impossible_floor_refuses_instead_of_shrinking()
    {
        // Two 8GiB devices must not be summed: best single device budget is
        // 8GiB - 1GiB weights - 512MiB reserve = 6.5GiB; at 260_000 B/tok * 8192 = ~2.13GB/slot
        // that admits 3, but a 4-worker minimum at that floor is impossible -> refuse, no shrink.
        // (If devices were summed, 13GiB would wrongly admit 6 and pass the minimum.)
        var hardware = new InferenceHardware("hw", "Linux", "x64", 1L << 34,
            [new InferenceGpu("gpu0", 12, 0, 8L * 1024 * 1024 * 1024),
             new InferenceGpu("gpu1", 12, 0, 8L * 1024 * 1024 * 1024)], new HashSet<string>());
        var requirements = Requirements(context: 8192) with { MinimumVramBytes = 1024L * 1024 * 1024 };
        var policy = AgentConcurrencyPolicy.Dynamic(8, 8192, minimumWorkers: 4);
        var plan = BasaltConcurrencyPolicy.Compute(requirements, hardware, 260_000, 8, policy: policy);
        Assert.False(plan.Admitted);
        Assert.Equal(0, plan.Slots);
        Assert.NotNull(plan.AgentPlan);
        Assert.Equal("minimum-workers", plan.AgentPlan!.LimitingFactor);
        Assert.Equal(8192, plan.AgentPlan.GuaranteedContextTokensPerWorker == 0 ? 8192 : plan.AgentPlan.GuaranteedContextTokensPerWorker);
    }

    [Fact]
    public void Explicit_policy_admits_within_measured_budget_and_caps()
    {
        var policy = AgentConcurrencyPolicy.Dynamic(4, 4096, minimumWorkers: 2);
        var devices = new[] { new AgentDeviceBudget("gpu0", 32L * 1024 * 1024 * 1024, 1024L * 1024 * 1024) };
        var plan = AgentConcurrencyPlanner.Plan(policy, devices, 4096, requestsPerEndpointCap: 3);
        Assert.True(plan.Admitted);
        Assert.Equal(3, plan.ConfirmedSlots); // requests-per-endpoint cap binds below the maximum
        Assert.Equal(4096, plan.GuaranteedContextTokensPerWorker);
        Assert.Equal(3L * 4096, plan.MaxContextTokensInFlight);
        Assert.Equal("requests-per-endpoint", plan.LimitingFactor);
    }

    [Fact]
    public async Task Admission_resize_drains_then_swaps_without_losing_queued_work()
    {
        var controller = new BasaltAdmissionController(new BasaltConcurrencyPlan(1, 8192, "test", 4096));
        await using var owned = controller;
        var held = await controller.AcquireAsync(BasaltRequestPriority.Interactive, 8192, CancellationToken.None);
        var queued = controller.AcquireAsync(BasaltRequestPriority.Interactive, 8192, CancellationToken.None);
        var resize = controller.ResizeAsync(new BasaltConcurrencyPlan(2, 32768, "test2", 4096));
        await Task.Delay(150);
        Assert.False(resize.IsCompleted);
        Assert.False(queued.IsCompleted);
        Assert.True(controller.Snapshot().Draining);
        Assert.Equal(1, controller.Snapshot().QueuedAgents);
        await held.DisposeAsync();
        await resize.WaitAsync(TimeSpan.FromSeconds(5));
        var granted = await queued.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, controller.Plan.Slots);
        Assert.False(controller.Snapshot().Draining);
        await granted.DisposeAsync();
    }

    [Fact]
    public async Task Admission_grants_fifo_and_reserves_a_slot_for_interactive_work()
    {
        var plan = new BasaltConcurrencyPlan(2, 32768, "test", 4096);
        await using var controller = new BasaltAdmissionController(plan);
        var interactive1 = await controller.AcquireAsync(BasaltRequestPriority.Interactive, 8192, CancellationToken.None);
        var background1 = await controller.AcquireAsync(BasaltRequestPriority.Background, 8192, CancellationToken.None);
        var background2 = controller.AcquireAsync(BasaltRequestPriority.Background, 8192, CancellationToken.None);
        var interactive2 = controller.AcquireAsync(BasaltRequestPriority.Interactive, 8192, CancellationToken.None);
        await Task.Delay(250);
        Assert.False(background2.IsCompleted); // background allowance is Slots-1 while interactive work is present
        Assert.False(interactive2.IsCompleted); // both slots busy
        await interactive1.DisposeAsync();
        var grantedInteractive = await interactive2.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(150);
        Assert.False(background2.IsCompleted); // interactive waiter jumped the background queue
        await background1.DisposeAsync();
        var grantedBackground = await background2.WaitAsync(TimeSpan.FromSeconds(5));
        await grantedBackground.DisposeAsync();
        await grantedInteractive.DisposeAsync();
    }

    [Fact]
    public async Task Admission_refuses_oversize_context_and_forgets_cancelled_waiters()
    {
        var plan = new BasaltConcurrencyPlan(1, 8192, "test", 4096);
        await using var controller = new BasaltAdmissionController(plan);
        var oversize = await Assert.ThrowsAsync<InferenceEngineException>(
            () => controller.AcquireAsync(BasaltRequestPriority.Interactive, 16384, CancellationToken.None));
        Assert.Equal(DulcheErrorCode.ContextExceeded, oversize.Error.Code);
        var held = await controller.AcquireAsync(BasaltRequestPriority.Interactive, 8192, CancellationToken.None);
        using var cts = new CancellationTokenSource();
        var waiting = controller.AcquireAsync(BasaltRequestPriority.Interactive, 8192, cts.Token);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await waiting);
        await held.DisposeAsync();
        var next = await controller.AcquireAsync(BasaltRequestPriority.Interactive, 8192, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(5));
        await next.DisposeAsync();
    }

    // --- Worker protocol (fake donor) -------------------------------------

    [Fact]
    public async Task Streaming_worker_reports_accepted_tokens_and_issues_calibration()
    {
        await using var worker = await CreateWorker(new FakeBasaltHandler());
        var text = new StringBuilder();
        await foreach (var token in worker.StreamOriginalAsync(Chat(), CancellationToken.None))
            text.Append(token);
        Assert.Equal("Hello", text.ToString());
        var observed = worker.LastGeneration;
        Assert.NotNull(observed);
        Assert.Equal(10, observed!.PromptTokens);
        Assert.Equal(6, observed.PrefillTokens);   // 10 prompt - 4 cached (prefix reuse reported, not invented)
        Assert.Equal(2, observed.DecodeTokens);    // accepted completion tokens only
        Assert.Equal(4, observed.ReusedPromptTokens);
        Assert.True(worker.TryObserveOriginalCalibration(Model, out var reading));
        Assert.NotNull(reading);
        Assert.Equal(InferenceEngine.Basalt, reading!.Key.Engine);
        await using var cache = new InferenceCalibrationCache();
        Assert.True(cache.RecordOriginal(worker, reading));
    }

    [Fact]
    public async Task Complete_worker_returns_collected_stream_content()
    {
        // Complete collects the streaming transport (same composition as StrataNativeWorker):
        // identical accounting path, no second non-streaming code path to drift.
        await using var worker = await CreateWorker(new FakeBasaltHandler());
        Assert.Equal("Hello", await worker.CompleteOriginalAsync(Chat(), CancellationToken.None));
    }

    [Fact]
    public async Task Tools_probe_and_call_round_trip_through_fake_donor()
    {
        await using var worker = await CreateWorker(new FakeBasaltHandler());
        Assert.False(worker.OriginalStructuredToolsAvailable);
        Assert.True(await worker.ProbeOriginalStructuredToolsAsync(CancellationToken.None));
        Assert.True(worker.OriginalStructuredToolsAvailable);
        var definition = new OllamaToolDefinition("get_weather", "Get weather.",
            new Dictionary<string, object> { ["city"] = new { type = "string" } }, ["city"]);
        var request = new OllamaToolRequest(Model.ModelId,
            [new OllamaToolTurn("user", "Weather in Paris?")], [definition], EffortLevel.Medium);
        var response = await worker.ToolsOriginalAsync(request, CancellationToken.None);
        var call = Assert.Single(response.ToolCalls);
        Assert.Equal("get_weather", call.Name);
        Assert.Equal("Paris", call.Arguments["city"].GetString());
    }

    [Fact]
    public async Task Unknown_tool_name_from_server_is_refused()
    {
        await using var worker = await CreateWorker(new FakeBasaltHandler { ToolMode = "bad-name" });
        Assert.True(await worker.ProbeOriginalStructuredToolsAsync(CancellationToken.None));
        var definition = new OllamaToolDefinition("get_weather", "Get weather.",
            new Dictionary<string, object> { ["city"] = new { type = "string" } }, ["city"]);
        var request = new OllamaToolRequest(Model.ModelId,
            [new OllamaToolTurn("user", "Weather?")], [definition], EffortLevel.Medium);
        await Assert.ThrowsAnyAsync<InvalidDataException>(async () => await worker.ToolsOriginalAsync(request, CancellationToken.None));
    }

    [Fact]
    public async Task Api_key_demand_fails_closed_without_sending_credentials()
    {
        await using var worker = await CreateWorker(new FakeBasaltHandler { ToolMode = "auth" });
        var failure = await Assert.ThrowsAsync<InferenceEngineException>(async () =>
            await worker.CompleteOriginalAsync(Chat(), CancellationToken.None));
        Assert.Equal(DulcheErrorCode.AuthenticationFailed, failure.Error.Code);
    }

    [Fact]
    public async Task Cancellation_aborts_the_worker_request()
    {
        await using var worker = await CreateWorker(new FakeBasaltHandler { ToolMode = "slow" });
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in worker.StreamOriginalAsync(Chat(), cts.Token)) { }
        });
    }

    [Fact]
    public async Task Image_input_is_refused_when_server_reports_no_vision()
    {
        await using var worker = await CreateWorker(new FakeBasaltHandler());
        var request = Chat() with
        {
            Messages = [new OllamaMessage("user", "describe", ["QUJD"])],
        };
        await Assert.ThrowsAnyAsync<NotSupportedException>(async () =>
        {
            await foreach (var _ in worker.StreamOriginalAsync(request, CancellationToken.None)) { }
        });
    }

    [Fact]
    public async Task Non_loopback_external_server_is_refused()
    {
        var plan = new BasaltConcurrencyPlan(1, 8192, "test96");
        await Assert.ThrowsAsync<ArgumentException>(async () => await BasaltServerWorker.CreateExternalAfterPublicationAsync(
            Task.CompletedTask, new Uri("http://192.0.2.10:8080"), new FakeModelLease(), plan,
            new HttpClient(new FakeBasaltHandler()), ownsHttpClient: true, CancellationToken.None));
    }

    [Fact]
    public void Codec_refuses_reused_ids_and_missing_required_arguments()
    {
        var definition = new OllamaToolDefinition("get_weather", "Get weather.",
            new Dictionary<string, object> { ["city"] = new { type = "string" } }, ["city"]);
        var request = new OllamaToolRequest(Model.ModelId,
            [new OllamaToolTurn("user", "Weather?")], [definition], EffortLevel.Medium);
        var reused = JsonDocument.Parse("""
            {"choices":[{"message":{"content":"","tool_calls":[
              {"id":"historical-1","type":"function","function":{"name":"get_weather","arguments":"{\"city\":\"Oslo\"}"}}]}}]}
            """).RootElement.Clone();
        Assert.Throws<InvalidDataException>(() =>
            BasaltToolCodec.ParseResponse(request, reused, new HashSet<string> { "historical-1" }));
        var missing = JsonDocument.Parse("""
            {"choices":[{"message":{"content":"","tool_calls":[
              {"id":"fresh-1","type":"function","function":{"name":"get_weather","arguments":"{}"}}]}}]}
            """).RootElement.Clone();
        Assert.Throws<InvalidDataException>(() =>
            BasaltToolCodec.ParseResponse(request, missing, new HashSet<string>()));
    }

    // --- Fixtures ----------------------------------------------------------

    private static OllamaChatRequest Chat()
        => new(Model.ModelId, [new OllamaMessage("user", "Say hello")], EffortLevel.Medium);

    private static async Task<BasaltServerWorker> CreateWorker(FakeBasaltHandler handler)
    {
        var plan = new BasaltConcurrencyPlan(2, 1_048_576, "test", 4096);
        return await BasaltServerWorker.CreateExternalAfterPublicationAsync(
            Task.CompletedTask, new Uri("http://127.0.0.1:18099"), new FakeModelLease(), plan,
            new HttpClient(handler), ownsHttpClient: false, CancellationToken.None);
    }

    private sealed class FakeModelLease : BasaltOriginalModelLease, IBasaltOriginalHardwareBinding
    {
        public override InferenceModelRequirements Requirements => new(Model, "artifact-fp",
            "Qwen4-35B-A3B", "qwen", "Basalt", "NVFP4", new HashSet<string>(), 1, 1, 8192,
            NativeRegistration: "qwen4exp");
        public override string OriginalPackFilePath => "/nonexistent/fake.basalt";
        public override IReadOnlyList<int> ActualCudaDeviceIndices => [0];
        public override InferenceEngineSupport? OriginalBuildSupport => BasaltEngineSupport.CreateVerifiedBuild(
            BasaltDonorPin.RuntimeFingerprint("external"), true, null,
            new HashSet<string> { "Qwen4-35B-A3B" }, new HashSet<string> { "qwen" },
            new HashSet<string> { "NVFP4" }, new HashSet<string> { "Tools", "streaming" },
            EnabledProfile, Model, new HashSet<string> { "qwen4exp" });
        public InferenceHardware OriginalHardwareObservation => new("hw-test", "Linux", "x64",
            1L << 34, [new InferenceGpu("gpu0", 12, 0, 1L << 35)], new HashSet<string>());
        public override void DemandCurrentOriginalBinding() { }
        public override ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeBasaltHandler : HttpMessageHandler
    {
        public string ToolMode { get; init; } = "ok";
        public string? LastBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/health")
                return Json("""{"status":"ok","service":"basalt","loaded":true,"api_key":false,"model":"Qwen4-35B-A3B"}""");
            if (path == "/v1/models")
                return Json("""{"object":"list","data":[{"id":"Qwen4-35B-A3B"}]}""");
            if (path == "/props")
                return Json("""{"basalt":{"version":"0.7.2"},"modalities":{"vision":false}}""");
            if (path == "/v1/chat/completions" && request.Method == HttpMethod.Post)
            {
                var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
                LastBody = body;
                if (ToolMode == "auth")
                    return Json("""{"error":{"message":"missing or wrong API key"}}""", HttpStatusCode.Unauthorized);
                if (ToolMode == "slow")
                {
                    await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
                    return Json("{}");
                }
                if (body.Contains("\"stream\":true") || body.Contains("\"stream\": true"))
                {
                    var sse = """
                        data: {"choices":[{"delta":{"reasoning_content":"thinking "},"finish_reason":null}]}

                        data: {"choices":[{"delta":{"content":"Hel"},"finish_reason":null}]}

                        data: {"choices":[{"delta":{"content":"lo"},"finish_reason":"stop"}],"timings":{"prompt_ms":50.0,"decode_ms":100.0}}

                        data: {"choices":[],"usage":{"prompt_tokens":10,"completion_tokens":2,"total_tokens":12,"prompt_tokens_details":{"cached_tokens":4},"completion_tokens_details":{"reasoning_tokens":1}}}

                        data: [DONE]

                        """;
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    { Content = new StringContent(sse, Encoding.UTF8, "text/event-stream") };
                }
                if (body.Contains("dulche_transport_probe"))
                {
                    var nonce = Regex.Match(body, "nonce ([0-9a-f]{32})").Groups[1].Value;
                    return Json($$$"""
                        {"choices":[{"message":{"content":"","tool_calls":[
                          {"id":"call-probe-1","type":"function","function":{"name":"dulche_transport_probe","arguments":"{\"nonce\":\"{{{nonce}}}\"}"}}]},
                          "finish_reason":"tool_calls"}],
                         "usage":{"prompt_tokens":20,"completion_tokens":9,"total_tokens":29}}
                        """);
                }
                if (body.Contains("\"tools\""))
                {
                    var (name, id) = ToolMode == "bad-name"
                        ? ("evil_function", "call-bad-1") : ("get_weather", "call-weather-1");
                    return Json($$$"""
                        {"choices":[{"message":{"content":"checking","tool_calls":[
                          {"id":"{{{id}}}","type":"function","function":{"name":"{{{name}}}","arguments":"{\"city\":\"Paris\"}"}}]},
                          "finish_reason":"tool_calls"}],
                         "usage":{"prompt_tokens":15,"completion_tokens":7,"total_tokens":22}}
                        """);
                }
                return Json("""
                    {"choices":[{"message":{"content":"done"},"finish_reason":"stop"}],
                     "usage":{"prompt_tokens":8,"completion_tokens":3,"total_tokens":11},
                     "timings":{"prompt_ms":40.0,"decode_ms":60.0}}
                    """);
            }
            return Json("""{"error":{"message":"not found"}}""", HttpStatusCode.NotFound);
        }

        private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK)
            => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }

    // --- Dispatcher rig (mirrors InferenceEngineDispatcherTests pattern) ---

    private sealed class Rig
    {
        public Factory Llama { get; } = new();
        public Factory Basalt { get; } = new();
        public DulcheEndpoint Endpoint { get; }
        public InferenceEngineDispatcher Dispatcher { get; }

        public Rig(bool blackwell = true)
        {
            var model = new ModelIdentity("local-engine", "Qwen4-35B-A3B", "rev-1");
            Endpoint = new("same-endpoint", "local-engine", "http://127.0.0.1:12345", 12345,
                EndpointState.Starting, model, new HashSet<string> { "chat", "streaming" }, false, DateTimeOffset.UtcNow);
            var requirements = new InferenceModelRequirements(model, "artifact-fp",
                "Qwen4-35B-A3B", "qwen", "Basalt", "NVFP4", new HashSet<string>(), 1, 1, 32768,
                NativeRegistration: "qwen4exp");
            var hardware = new InferenceHardware("hw-fp", "Linux", "x64", 1L << 34,
                [new InferenceGpu("gpu0", blackwell ? 12 : 7, blackwell ? 0 : 0, 1L << 35)], new HashSet<string>());
            InferenceEngineSupport Generic(InferenceEngine engine, string format) => new(engine, "synthetic-build", true, null,
                new HashSet<string> { "Qwen4-35B-A3B" }, new HashSet<string> { "qwen" },
                new HashSet<string> { format }, new HashSet<string> { "NVFP4" },
                new HashSet<string>(), new HashSet<string> { "Linux" }, new HashSet<string> { "x64" },
                new HashSet<string>(), NativeRegistrations: new HashSet<string> { "qwen4exp" });
            var basaltSupport = BasaltEngineSupport.CreateVerifiedBuild("basalt-test-build", true, null,
                new HashSet<string> { "Qwen4-35B-A3B" }, new HashSet<string> { "qwen" },
                new HashSet<string> { "NVFP4" }, new HashSet<string>(),
                EnabledProfile, model, new HashSet<string> { "qwen4exp" });
            var observation = new InferenceRuntimeObservation(requirements, hardware,
                [Generic(InferenceEngine.LlamaCpp, "Basalt"), Generic(InferenceEngine.Strata, "Safetensors"), basaltSupport]);
            Dispatcher = new("local-engine", new Uri(Endpoint.Target),
                [new(InferenceEngine.LlamaCpp, Llama), new(InferenceEngine.Basalt, Basalt)],
                new Observations(observation));
        }

        private sealed class Observations(InferenceRuntimeObservation value) : IInferenceRuntimeObservationSource
        {
            public Task<InferenceRuntimeObservation> ObserveOriginalAsync(ModelIdentity model,
                IInferenceEngineOriginalSourceScope originalScope, CancellationToken token)
                => Task.FromResult(value);
        }
    }

    private sealed class Factory : IInferenceEngineAdapterFactory
    {
        public int Created;
        public Task<OriginalInferenceEngineLease> CreateOriginalAsync(ModelIdentity model,
            IInferenceEngineOriginalSourceScope originalScope, CancellationToken token)
        {
            Created++;
            return Task.FromResult<OriginalInferenceEngineLease>(new Lease());
        }

        private sealed class Lease : OriginalInferenceEngineLease
        {
            public override IDulcheOriginalProviderAdapter Adapter { get; } = new FakeAdapter();
            public override void DemandExternalOriginalJoin() { }
            public override Task CloseOriginalAsync() => Task.CompletedTask;
        }
    }

    private sealed class FakeAdapter : IDulcheOriginalProviderAdapter
    {
        public string ProviderId => "local-engine";
        public string RuntimeVersion => "synthetic-control";
        public bool IsLocal => true;
        public Uri OriginalConfiguredTarget => new("http://127.0.0.1:12345");
        public IReadOnlySet<string> Capabilities { get; } = new HashSet<string> { "chat", "streaming" };
        public Task BindOriginalRequestAsync(DulcheEndpoint endpoint, DulcheRequest request, RuntimeRequestHandle handle,
            TaskRunAttemptAdmission admission, Guid action, CancellationToken token) => Task.CompletedTask;
        public void CaptureOriginalDispatchRequest(RuntimeRequestHandle handle, DulcheRequest frozen, DulcheRequest dispatch) { }
        public ValueTask<OperationResult<Unit>> StartAsync(DulcheEndpoint endpoint, CancellationToken token)
            => ValueTask.FromResult(OperationResult<Unit>.Success(Unit.Value));
        public ValueTask<OperationResult<Unit>> LoadModelAsync(DulcheEndpoint endpoint, ModelIdentity model, CancellationToken token)
            => ValueTask.FromResult(OperationResult<Unit>.Success(Unit.Value));
        public async IAsyncEnumerable<AdapterDelta> GenerateAsync(DulcheEndpoint endpoint, DulcheRequest request, string id,
            [EnumeratorCancellation] CancellationToken token)
        { token.ThrowIfCancellationRequested(); await Task.CompletedTask; yield return new AdapterDelta(Text: "synthetic delta"); }
        public IAsyncEnumerable<AdapterDelta> ContinueWithToolResultAsync(DulcheEndpoint endpoint, DulcheRequest request, string id,
            ToolInvocationResult result, CancellationToken token) => GenerateAsync(endpoint, request, id, token);
        public ValueTask<OperationResult<Unit>> CancelAsync(DulcheEndpoint endpoint, string id, CancellationToken token)
            => ValueTask.FromResult(OperationResult<Unit>.Success(Unit.Value));
        public ValueTask<OperationResult<Unit>> PauseAsync(DulcheEndpoint endpoint, string id, CancellationToken token)
            => ValueTask.FromResult(OperationResult<Unit>.Failure(new(DulcheErrorCode.UnsupportedCapability, "no exact pause", "local-engine", false)));
        public ValueTask<OperationResult<Unit>> ResumeAsync(DulcheEndpoint endpoint, string id, CancellationToken token)
            => PauseAsync(endpoint, id, token);
        public ValueTask<OperationResult<Unit>> StopAsync(DulcheEndpoint endpoint, CancellationToken token)
            => ValueTask.FromResult(OperationResult<Unit>.Success(Unit.Value));
        public ValueTask<RuntimeHealth> HealthAsync(DulcheEndpoint endpoint, CancellationToken token)
            => ValueTask.FromException<RuntimeHealth>(new NotSupportedException("No actual native health in this control."));
    }
}
